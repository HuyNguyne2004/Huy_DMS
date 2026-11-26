using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Files.Commands.UploadFile;

public sealed class UploadQuotaExceededException(string message) : InvalidOperationException(message);

// All counter writers use one ordered SQL delta protocol, including shared providers.
public sealed class UploadQuota(IApplicationDbContext db)
{
    public async Task ReserveStagingAsync(Guid providerId, long bytes, long limit, CancellationToken ct)
    {
        if (bytes <= 0 || limit < bytes) throw new UploadQuotaExceededException("Temporary storage limit exceeded.");
        if (db.Database.IsRelational())
        {
            var updated = await db.StorageProviders.IgnoreQueryFilters()
                .Where(p => p.Id == providerId && p.StagingUsedBytes <= limit - bytes)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.StagingUsedBytes,
                    p => p.StagingUsedBytes + bytes), ct);
            if (updated != 1) throw new UploadQuotaExceededException("Temporary storage limit exceeded.");
        }
        else
        {
            var p = await db.StorageProviders.IgnoreQueryFilters()
                .FirstOrDefaultAsync(x => x.Id == providerId, ct);
            if (p == null || p.StagingUsedBytes > limit - bytes)
                throw new UploadQuotaExceededException("Temporary storage limit exceeded.");
            p.StagingUsedBytes += bytes;
        }
    }

    public async Task ReleaseStagingAsync(Guid providerId, long bytes, CancellationToken ct)
    {
        if (bytes <= 0) return;
        if (db.Database.IsRelational())
        {
            await db.StorageProviders.IgnoreQueryFilters().Where(p => p.Id == providerId)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.StagingUsedBytes,
                    p => p.StagingUsedBytes >= bytes ? p.StagingUsedBytes - bytes : 0), ct);
        }
        else
        {
            var p = await db.StorageProviders.IgnoreQueryFilters()
                .FirstOrDefaultAsync(x => x.Id == providerId, ct);
            if (p != null)
                p.StagingUsedBytes = p.StagingUsedBytes >= bytes ? p.StagingUsedBytes - bytes : 0;
        }
    }

    public async Task AdjustStagingAsync(Guid providerId, long delta, long limit, CancellationToken ct)
    {
        if (delta > 0)
        {
            if (db.Database.IsRelational())
            {
                if (limit < delta || await db.StorageProviders.IgnoreQueryFilters()
                    .Where(p => p.Id == providerId && p.StagingUsedBytes <= limit - delta)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.StagingUsedBytes,
                        p => p.StagingUsedBytes + delta), ct) != 1)
                    throw new UploadQuotaExceededException("Temporary storage limit exceeded.");
            }
            else
            {
                var p = await db.StorageProviders.IgnoreQueryFilters()
                    .FirstOrDefaultAsync(x => x.Id == providerId, ct);
                if (p == null || p.StagingUsedBytes > limit - delta)
                    throw new UploadQuotaExceededException("Temporary storage limit exceeded.");
                p.StagingUsedBytes += delta;
            }
        }
        else if (delta < 0)
            await ReleaseStagingAsync(providerId, checked(-delta), ct);
    }

    // Call in a SQL transaction after deleting the immutable object; the CAS and
    // provider counter release then commit together, so retries cannot double-refund.
    public async Task<bool> RecordPhysicalCleanupAsync(Guid contentVersionId, CancellationToken ct)
    {
        var version = await db.FileContentVersions.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(v => v.Id == contentVersionId, ct);
        if (version is null || version.RetainedStagingBytes <= 0) return false;
        var updated = await db.FileContentVersions.IgnoreQueryFilters()
            .Where(v => v.Id == contentVersionId && v.ProviderId == version.ProviderId
                && v.RetainedStagingBytes == version.RetainedStagingBytes
                && v.PhysicalStorageDeletedAt == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(v => v.RetainedStagingBytes, 0L)
                .SetProperty(v => v.PhysicalStorageDeletedAt, DateTimeOffset.UtcNow), ct);
        if (updated != 1) return false;
        await ReleaseStagingAsync(version.ProviderId, version.RetainedStagingBytes, ct);
        return true;
    }

    public async Task ReserveAsync(Guid tenantId, Guid? departmentId, Guid userId,
        Guid providerId, long bytes, CancellationToken ct, long? providerBytes = null)
    {
        var providerCharge = providerBytes ?? bytes;
        if (bytes < 0 || providerCharge < 0) throw new ArgumentOutOfRangeException(nameof(bytes));
        if (await db.StorageProviders.IgnoreQueryFilters().AnyAsync(p => p.Id == providerId && p.MigrationReadOnly, ct))
            throw new UploadQuotaExceededException("Storage provider is read-only during migration.");
        if (bytes > 0)
        {
            if (db.Database.IsRelational())
            {
                if (await db.Tenants.IgnoreQueryFilters().Where(t => t.Id == tenantId
                    && t.StorageQuotaBytes >= bytes && t.StorageUsedBytes <= t.StorageQuotaBytes - bytes)
                    .ExecuteUpdateAsync(s => s.SetProperty(t => t.StorageUsedBytes,
                        t => t.StorageUsedBytes + bytes), ct) != 1)
                    throw new UploadQuotaExceededException("Tenant storage quota exceeded.");
            }
            else
            {
                var t = await db.Tenants.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == tenantId, ct);
                if (t == null || t.StorageQuotaBytes < bytes || t.StorageUsedBytes > t.StorageQuotaBytes - bytes)
                    throw new UploadQuotaExceededException("Tenant storage quota exceeded.");
                t.StorageUsedBytes += bytes;
            }
        }
        if (bytes > 0 && departmentId.HasValue)
        {
            if (db.Database.IsRelational())
            {
                if (await db.Departments.IgnoreQueryFilters()
                    .Where(d => d.Id == departmentId && d.TenantId == tenantId && d.QuotaBytes >= bytes
                        && d.UsedBytes <= d.QuotaBytes - bytes)
                    .ExecuteUpdateAsync(s => s.SetProperty(d => d.UsedBytes, d => d.UsedBytes + bytes), ct) != 1)
                    throw new UploadQuotaExceededException("Department storage quota exceeded.");
            }
            else
            {
                var d = await db.Departments.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == departmentId && x.TenantId == tenantId, ct);
                if (d == null || d.QuotaBytes < bytes || d.UsedBytes > d.QuotaBytes - bytes)
                    throw new UploadQuotaExceededException("Department storage quota exceeded.");
                d.UsedBytes += bytes;
            }
        }
        if (bytes > 0)
        {
            if (db.Database.IsRelational())
            {
                var userQuota = await db.UserStorageQuotas.IgnoreQueryFilters().AsNoTracking()
                    .FirstOrDefaultAsync(q => q.UserId == userId, ct);
                if (userQuota is not null)
                {
                    if (userQuota.QuotaBytes > 0)
                    {
                        if (await db.UserStorageQuotas.IgnoreQueryFilters().Where(q => q.UserId == userId
                            && q.QuotaBytes >= bytes && q.UsedBytes <= q.QuotaBytes - bytes)
                            .ExecuteUpdateAsync(s => s.SetProperty(q => q.UsedBytes, q => q.UsedBytes + bytes), ct) != 1)
                            throw new UploadQuotaExceededException("User storage quota exceeded.");
                    }
                    else
                    {
                        await db.UserStorageQuotas.IgnoreQueryFilters().Where(q => q.UserId == userId)
                            .ExecuteUpdateAsync(s => s.SetProperty(q => q.UsedBytes, q => q.UsedBytes + bytes), ct);
                    }
                }
            }
            else
            {
                var userQuota = await db.UserStorageQuotas.IgnoreQueryFilters()
                    .FirstOrDefaultAsync(q => q.UserId == userId, ct);
                if (userQuota is not null)
                {
                    if (userQuota.QuotaBytes > 0)
                    {
                        if (userQuota.QuotaBytes < bytes || userQuota.UsedBytes > userQuota.QuotaBytes - bytes)
                            throw new UploadQuotaExceededException("User storage quota exceeded.");
                        userQuota.UsedBytes += bytes;
                    }
                    else
                    {
                        userQuota.UsedBytes += bytes;
                    }
                }
            }
        }
        if (providerCharge > 0)
        {
            if (db.Database.IsRelational())
            {
                var provider = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking()
                    .FirstOrDefaultAsync(p => p.Id == providerId, ct);
                if (provider is not null)
                {
                    if (provider.TotalCapacityBytes > 0)
                    {
                        if (await db.StorageProviders.IgnoreQueryFilters().Where(p => p.Id == providerId
                            && p.TotalCapacityBytes >= providerCharge
                            && p.UsedCapacityBytes <= p.TotalCapacityBytes - providerCharge)
                            .ExecuteUpdateAsync(s => s.SetProperty(p => p.UsedCapacityBytes,
                                p => p.UsedCapacityBytes + providerCharge), ct) != 1)
                            throw new UploadQuotaExceededException("Provider storage quota exceeded.");
                    }
                    else
                    {
                        await db.StorageProviders.IgnoreQueryFilters().Where(p => p.Id == providerId)
                            .ExecuteUpdateAsync(s => s.SetProperty(p => p.UsedCapacityBytes,
                                p => p.UsedCapacityBytes + providerCharge), ct);
                    }
                }
            }
            else
            {
                var provider = await db.StorageProviders.IgnoreQueryFilters()
                    .FirstOrDefaultAsync(p => p.Id == providerId, ct);
                if (provider is not null)
                {
                    if (provider.TotalCapacityBytes > 0)
                    {
                        if (provider.TotalCapacityBytes < providerCharge || provider.UsedCapacityBytes > provider.TotalCapacityBytes - providerCharge)
                            throw new UploadQuotaExceededException("Provider storage quota exceeded.");
                        provider.UsedCapacityBytes += providerCharge;
                    }
                    else
                    {
                        provider.UsedCapacityBytes += providerCharge;
                    }
                }
            }
        }
    }

    /// <summary>
    /// Conditional UsedBytes += bytes on the leaf allocation and all ancestors.
    /// Condition: UsedBytes &lt;= GrantedBytes - bytes. Any 0-row update throws UploadQuotaExceededException.
    /// Also updates owner aggregates and provider capacity.
    /// </summary>
    public async Task ReserveAllocationAsync(Guid allocationId, long bytes, CancellationToken ct,
        long? providerBytes = null)
    {
        if (bytes < 0) throw new ArgumentOutOfRangeException(nameof(bytes));
        var providerCharge = providerBytes ?? bytes;

        // Wrap in a transaction so a failed ancestor check rolls back the leaf update.
        if (db.Database.IsRelational() && db.Database.CurrentTransaction == null)
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            try
            {
                await ReserveAllocationCoreAsync(allocationId, bytes, ct, providerCharge);
                await tx.CommitAsync(ct);
            }
            catch
            {
                await tx.RollbackAsync(CancellationToken.None);
                throw;
            }
            return;
        }

        await ReserveAllocationCoreAsync(allocationId, bytes, ct, providerCharge);
    }

    private async Task ReserveAllocationCoreAsync(Guid allocationId, long bytes, CancellationToken ct, long providerCharge)
    {
        if (await db.QuotaAllocations.IgnoreQueryFilters().AnyAsync(a => a.Id == allocationId
            && db.StorageProviders.IgnoreQueryFilters().Any(p => p.Id == a.StorageProviderId && p.MigrationReadOnly), ct))
            throw new UploadQuotaExceededException("Storage provider is read-only during migration.");
        // Kiểm tra dung lượng thật của provider TRƯỚC để không cần hoàn tác nếu thất bại.
        if (providerCharge > 0)
        {
            var leafAlloc = await db.QuotaAllocations.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(a => a.Id == allocationId, ct);
            if (leafAlloc?.StorageProviderId is Guid pId)
            {
                var pCheck = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking()
                    .FirstOrDefaultAsync(p => p.Id == pId, ct);
                if (pCheck is not null && pCheck.TotalCapacityBytes > 0)
                {
                    if (CleanArchCqrs.Application.Features.Quota.Allocation.ProviderCapacity.RealFreeBytes(pCheck) < providerCharge)
                        throw new UploadQuotaExceededException(QuotaMessages.ProviderFull);
                }
            }
        }

        // Walk the allocation chain leaf → root, conditionally reserving each level.
        var currentId = allocationId;
        Guid? providerId = null;
        Guid? tenantId = null;
        Guid? ownerId = null;
        Guid? departmentOwnerId = null;
        Domain.Enums.QuotaOwnerKind ownerKind = default;

        while (true)
        {
            var alloc = await db.QuotaAllocations.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(a => a.Id == currentId, ct)
                ?? throw new UploadQuotaExceededException(QuotaMessages.NoPart);

            if (bytes > 0)
            {
                if (db.Database.IsRelational())
                {
                    var updated = await db.QuotaAllocations.IgnoreQueryFilters()
                        .Where(a => a.Id == currentId && a.UsedBytes <= a.GrantedBytes - bytes)
                        .ExecuteUpdateAsync(s => s.SetProperty(a => a.UsedBytes, a => a.UsedBytes + bytes), ct);
                    if (updated != 1)
                        throw new UploadQuotaExceededException(QuotaMessages.Locked);
                }
                else
                {
                    var allocEntity = await db.QuotaAllocations.IgnoreQueryFilters()
                        .FirstOrDefaultAsync(a => a.Id == currentId, ct)!;
                    if (allocEntity == null || allocEntity.UsedBytes > allocEntity.GrantedBytes - bytes)
                        throw new UploadQuotaExceededException(QuotaMessages.Locked);
                    allocEntity.UsedBytes += bytes;
                }
            }

            // Capture leaf info for aggregate/provider updates.
            if (currentId == allocationId)
            {
                providerId = alloc.StorageProviderId;
                tenantId = alloc.TenantId;
                ownerId = alloc.OwnerId;
                ownerKind = alloc.OwnerKind;
            }

            // Ghi lại departmentId khi gặp phần có OwnerKind == Department.
            if (alloc.OwnerKind == Domain.Enums.QuotaOwnerKind.Department)
                departmentOwnerId = alloc.OwnerId;

            if (!alloc.ParentAllocationId.HasValue) break;
            currentId = alloc.ParentAllocationId.Value;
        }

        // Update owner aggregate.
        if (bytes > 0 && ownerId.HasValue)
        {
            if (ownerKind == Domain.Enums.QuotaOwnerKind.User)
            {
                if (db.Database.IsRelational())
                {
                    var updated = await db.UserStorageQuotas.IgnoreQueryFilters()
                        .Where(q => q.UserId == ownerId && q.UsedBytes <= q.QuotaBytes - bytes)
                        .ExecuteUpdateAsync(s => s.SetProperty(q => q.UsedBytes, q => q.UsedBytes + bytes), ct);
                    if (updated != 1)
                        throw new UploadQuotaExceededException(QuotaMessages.Locked);
                }
                else
                {
                    var q = await db.UserStorageQuotas.IgnoreQueryFilters()
                        .FirstOrDefaultAsync(x => x.UserId == ownerId, ct);
                    if (q != null)
                    {
                        if (q.UsedBytes > q.QuotaBytes - bytes)
                            throw new UploadQuotaExceededException(QuotaMessages.Locked);
                        q.UsedBytes += bytes;
                    }
                }
            }
            else if (ownerKind == Domain.Enums.QuotaOwnerKind.DepartmentShared && tenantId.HasValue)
            {
                if (db.Database.IsRelational())
                {
                    var updated = await db.Departments.IgnoreQueryFilters()
                        .Where(d => d.Id == ownerId && d.SharedUsedBytes <= d.SharedQuotaBytes - bytes)
                        .ExecuteUpdateAsync(s => s.SetProperty(d => d.SharedUsedBytes, d => d.SharedUsedBytes + bytes), ct);
                    if (updated != 1)
                        throw new UploadQuotaExceededException(QuotaMessages.Locked);
                }
                else
                {
                    var d = await db.Departments.IgnoreQueryFilters()
                        .FirstOrDefaultAsync(x => x.Id == ownerId, ct);
                    if (d != null)
                    {
                        if (d.SharedUsedBytes > d.SharedQuotaBytes - bytes)
                            throw new UploadQuotaExceededException(QuotaMessages.Locked);
                        d.SharedUsedBytes += bytes;
                    }
                }
                // DepartmentShared cũng tính vào tổng Department.UsedBytes.
                departmentOwnerId = ownerId;
            }
        }

        // Cập nhật Department.UsedBytes (bao gồm cả phần từ User và DepartmentShared).
        if (bytes > 0 && departmentOwnerId.HasValue)
        {
            if (db.Database.IsRelational())
            {
                var updated = await db.Departments.IgnoreQueryFilters()
                    .Where(d => d.Id == departmentOwnerId && d.UsedBytes <= d.QuotaBytes - bytes)
                    .ExecuteUpdateAsync(s => s.SetProperty(d => d.UsedBytes, d => d.UsedBytes + bytes), ct);
                if (updated != 1)
                    throw new UploadQuotaExceededException(QuotaMessages.Locked);
            }
            else
            {
                var d = await db.Departments.IgnoreQueryFilters()
                    .FirstOrDefaultAsync(x => x.Id == departmentOwnerId, ct);
                if (d != null)
                {
                    if (d.UsedBytes > d.QuotaBytes - bytes)
                        throw new UploadQuotaExceededException(QuotaMessages.Locked);
                    d.UsedBytes += bytes;
                }
            }
        }

        // Update tenant aggregate.
        if (bytes > 0 && tenantId.HasValue)
        {
            if (db.Database.IsRelational())
            {
                var updated = await db.Tenants.IgnoreQueryFilters()
                    .Where(t => t.Id == tenantId && t.StorageUsedBytes <= t.StorageQuotaBytes - bytes)
                    .ExecuteUpdateAsync(s => s.SetProperty(t => t.StorageUsedBytes, t => t.StorageUsedBytes + bytes), ct);
                if (updated != 1)
                    throw new UploadQuotaExceededException(QuotaMessages.Locked);
            }
            else
            {
                var t = await db.Tenants.IgnoreQueryFilters()
                    .FirstOrDefaultAsync(x => x.Id == tenantId, ct);
                if (t != null)
                {
                    if (t.StorageUsedBytes > t.StorageQuotaBytes - bytes)
                        throw new UploadQuotaExceededException(QuotaMessages.Locked);
                    t.StorageUsedBytes += bytes;
                }
            }
        }

        // Update provider capacity.
        if (providerCharge > 0 && providerId.HasValue)
        {
            if (db.Database.IsRelational())
            {
                if (await db.StorageProviders.IgnoreQueryFilters()
                    .Where(p => p.Id == providerId && !p.MigrationReadOnly && (p.TotalCapacityBytes <= 0
                        || p.TotalCapacityBytes - p.ExternalUsedBytes - p.UsedCapacityBytes - p.MigrationReservedBytes - p.MigrationRetainedBytes >= providerCharge))
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.UsedCapacityBytes,
                        p => p.UsedCapacityBytes + providerCharge), ct) != 1) throw new UploadQuotaExceededException(QuotaMessages.ProviderFull);
            }
            else
            {
                var p = await db.StorageProviders.IgnoreQueryFilters()
                    .FirstOrDefaultAsync(x => x.Id == providerId, ct);
                if (p != null) p.UsedCapacityBytes += providerCharge;
            }
        }
    }

    /// <summary>
    /// Unconditional subtraction clamped at 0 on the leaf allocation and all ancestors.
    /// </summary>
    public async Task ReleaseAllocationAsync(Guid allocationId, long bytes, CancellationToken ct,
        long? providerBytes = null)
    {
        if (bytes < 0) throw new ArgumentOutOfRangeException(nameof(bytes));
        var providerRefund = providerBytes ?? bytes;

        var currentId = allocationId;
        Guid? providerId = null;
        Guid? tenantId = null;
        Guid? ownerId = null;
        Guid? departmentOwnerId = null;
        Domain.Enums.QuotaOwnerKind ownerKind = default;

        while (true)
        {
            var alloc = await db.QuotaAllocations.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(a => a.Id == currentId, ct);
            if (alloc == null) break;

            if (bytes > 0)
            {
                if (db.Database.IsRelational())
                {
                    await db.QuotaAllocations.IgnoreQueryFilters()
                        .Where(a => a.Id == currentId)
                        .ExecuteUpdateAsync(s => s.SetProperty(a => a.UsedBytes,
                            a => a.UsedBytes >= bytes ? a.UsedBytes - bytes : 0), ct);
                }
                else
                {
                    var allocEntity = await db.QuotaAllocations.IgnoreQueryFilters()
                        .FirstOrDefaultAsync(a => a.Id == currentId, ct);
                    if (allocEntity != null)
                        allocEntity.UsedBytes = allocEntity.UsedBytes >= bytes ? allocEntity.UsedBytes - bytes : 0;
                }
            }

            if (currentId == allocationId)
            {
                providerId = alloc.StorageProviderId;
                tenantId = alloc.TenantId;
                ownerId = alloc.OwnerId;
                ownerKind = alloc.OwnerKind;
            }

            // Ghi lại departmentId khi gặp phần có OwnerKind == Department.
            if (alloc.OwnerKind == Domain.Enums.QuotaOwnerKind.Department)
                departmentOwnerId = alloc.OwnerId;

            if (!alloc.ParentAllocationId.HasValue) break;
            currentId = alloc.ParentAllocationId.Value;
        }

        // Release owner aggregate.
        if (bytes > 0 && ownerId.HasValue)
        {
            if (ownerKind == Domain.Enums.QuotaOwnerKind.User)
            {
                if (db.Database.IsRelational())
                    await db.UserStorageQuotas.IgnoreQueryFilters()
                        .Where(q => q.UserId == ownerId)
                        .ExecuteUpdateAsync(s => s.SetProperty(q => q.UsedBytes,
                            q => q.UsedBytes >= bytes ? q.UsedBytes - bytes : 0), ct);
                else
                {
                    var q = await db.UserStorageQuotas.IgnoreQueryFilters()
                        .FirstOrDefaultAsync(x => x.UserId == ownerId, ct);
                    if (q != null) q.UsedBytes = q.UsedBytes >= bytes ? q.UsedBytes - bytes : 0;
                }
            }
            else if (ownerKind == Domain.Enums.QuotaOwnerKind.DepartmentShared)
            {
                if (db.Database.IsRelational())
                    await db.Departments.IgnoreQueryFilters()
                        .Where(d => d.Id == ownerId)
                        .ExecuteUpdateAsync(s => s.SetProperty(d => d.SharedUsedBytes,
                            d => d.SharedUsedBytes >= bytes ? d.SharedUsedBytes - bytes : 0), ct);
                else
                {
                    var d = await db.Departments.IgnoreQueryFilters()
                        .FirstOrDefaultAsync(x => x.Id == ownerId, ct);
                    if (d != null) d.SharedUsedBytes = d.SharedUsedBytes >= bytes ? d.SharedUsedBytes - bytes : 0;
                }
                // DepartmentShared cũng tính vào tổng Department.UsedBytes.
                departmentOwnerId = ownerId;
            }
        }

        // Giải phóng Department.UsedBytes (bao gồm cả phần từ User và DepartmentShared).
        if (bytes > 0 && departmentOwnerId.HasValue)
        {
            if (db.Database.IsRelational())
                await db.Departments.IgnoreQueryFilters()
                    .Where(d => d.Id == departmentOwnerId)
                    .ExecuteUpdateAsync(s => s.SetProperty(d => d.UsedBytes,
                        d => d.UsedBytes >= bytes ? d.UsedBytes - bytes : 0), ct);
            else
            {
                var d = await db.Departments.IgnoreQueryFilters()
                    .FirstOrDefaultAsync(x => x.Id == departmentOwnerId, ct);
                if (d != null) d.UsedBytes = d.UsedBytes >= bytes ? d.UsedBytes - bytes : 0;
            }
        }

        // Release tenant aggregate.
        if (bytes > 0 && tenantId.HasValue)
        {
            if (db.Database.IsRelational())
                await db.Tenants.IgnoreQueryFilters()
                    .Where(t => t.Id == tenantId)
                    .ExecuteUpdateAsync(s => s.SetProperty(t => t.StorageUsedBytes,
                        t => t.StorageUsedBytes >= bytes ? t.StorageUsedBytes - bytes : 0), ct);
            else
            {
                var t = await db.Tenants.IgnoreQueryFilters()
                    .FirstOrDefaultAsync(x => x.Id == tenantId, ct);
                if (t != null) t.StorageUsedBytes = t.StorageUsedBytes >= bytes ? t.StorageUsedBytes - bytes : 0;
            }
        }

        // Release provider capacity.
        if (providerRefund > 0 && providerId.HasValue)
        {
            if (db.Database.IsRelational())
                await db.StorageProviders.IgnoreQueryFilters()
                    .Where(p => p.Id == providerId)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.UsedCapacityBytes,
                        p => p.UsedCapacityBytes >= providerRefund ? p.UsedCapacityBytes - providerRefund : 0), ct);
            else
            {
                var p = await db.StorageProviders.IgnoreQueryFilters()
                    .FirstOrDefaultAsync(x => x.Id == providerId, ct);
                if (p != null) p.UsedCapacityBytes = p.UsedCapacityBytes >= providerRefund ? p.UsedCapacityBytes - providerRefund : 0;
            }
        }
    }

    public async Task ReleaseAsync(Guid tenantId, Guid? departmentId, Guid userId,
        Guid providerId, long bytes, CancellationToken ct, long? providerBytes = null)
    {
        var providerRefund = providerBytes ?? bytes;
        if (bytes < 0 || providerRefund < 0) throw new ArgumentOutOfRangeException(nameof(bytes));
        if (db.Database.IsRelational())
        {
            if (bytes > 0) await db.Tenants.IgnoreQueryFilters().Where(t => t.Id == tenantId)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.StorageUsedBytes,
                    t => t.StorageUsedBytes >= bytes ? t.StorageUsedBytes - bytes : 0), ct);
            if (bytes > 0 && departmentId.HasValue)
                await db.Departments.IgnoreQueryFilters().Where(d => d.Id == departmentId && d.TenantId == tenantId)
                    .ExecuteUpdateAsync(s => s.SetProperty(d => d.UsedBytes,
                        d => d.UsedBytes >= bytes ? d.UsedBytes - bytes : 0), ct);
            if (bytes > 0) await db.UserStorageQuotas.IgnoreQueryFilters().Where(q => q.UserId == userId)
                .ExecuteUpdateAsync(s => s.SetProperty(q => q.UsedBytes,
                    q => q.UsedBytes >= bytes ? q.UsedBytes - bytes : 0), ct);
            if (providerRefund > 0) await db.StorageProviders.IgnoreQueryFilters().Where(p => p.Id == providerId)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.UsedCapacityBytes,
                    p => p.UsedCapacityBytes >= providerRefund ? p.UsedCapacityBytes - providerRefund : 0), ct);
        }
        else
        {
            if (bytes > 0)
            {
                var t = await db.Tenants.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == tenantId, ct);
                if (t != null) t.StorageUsedBytes = t.StorageUsedBytes >= bytes ? t.StorageUsedBytes - bytes : 0;
            }
            if (bytes > 0 && departmentId.HasValue)
            {
                var d = await db.Departments.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == departmentId && x.TenantId == tenantId, ct);
                if (d != null) d.UsedBytes = d.UsedBytes >= bytes ? d.UsedBytes - bytes : 0;
            }
            if (bytes > 0)
            {
                var q = await db.UserStorageQuotas.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.UserId == userId, ct);
                if (q != null) q.UsedBytes = q.UsedBytes >= bytes ? q.UsedBytes - bytes : 0;
            }
            if (providerRefund > 0)
            {
                var p = await db.StorageProviders.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == providerId, ct);
                if (p != null) p.UsedCapacityBytes = p.UsedCapacityBytes >= providerRefund ? p.UsedCapacityBytes - providerRefund : 0;
            }
        }
    }
}
