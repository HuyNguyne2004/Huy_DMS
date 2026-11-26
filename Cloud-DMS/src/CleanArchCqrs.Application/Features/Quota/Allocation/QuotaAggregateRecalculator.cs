using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Quota.Allocation;

/// <summary>
/// Triển khai <see cref="IQuotaAggregateRecalculator"/>: tính lại các bộ đếm tổng hợp
/// từ dữ liệu thực trong bảng QuotaAllocation.
/// Không gửi thông báo; chỉ gọi SaveChangesAsync một lần.
/// </summary>
public sealed class QuotaAggregateRecalculator(IApplicationDbContext db) : IQuotaAggregateRecalculator
{
    public async Task RecalculateAsync(CancellationToken ct = default)
    {
        // ── 1. Department.UsedBytes = Σ UsedBytes các phần Department ──────────
        var deptUsed = await db.QuotaAllocations.IgnoreQueryFilters()
            .Where(a => a.OwnerKind == QuotaOwnerKind.Department)
            .GroupBy(a => a.OwnerId)
            .Select(g => new { 
                DeptId = g.Key, 
                Used = g.Sum(a => a.UsedBytes),
                Granted = g.Sum(a => a.GrantedBytes)
            })
            .ToListAsync(ct);

        foreach (var item in deptUsed)
        {
            var dept = await db.Departments.IgnoreQueryFilters()
                .FirstOrDefaultAsync(d => d.Id == item.DeptId, ct);
            if (dept != null)
            {
                long used = item.Used >= 0 ? item.Used : 0;
                long granted = item.Granted >= 0 ? item.Granted : 0;
                if (granted > 0 || dept.QuotaBytes < used)
                {
                    dept.QuotaBytes = Math.Max(dept.QuotaBytes, Math.Max(granted, used));
                }
                dept.UsedBytes = used;
            }
        }

        // ── 2. Department.SharedUsedBytes = Σ UsedBytes các phần DepartmentShared ──
        var sharedUsed = await db.QuotaAllocations.IgnoreQueryFilters()
            .Where(a => a.OwnerKind == QuotaOwnerKind.DepartmentShared)
            .GroupBy(a => a.OwnerId)
            .Select(g => new { 
                DeptId = g.Key, 
                Used = g.Sum(a => a.UsedBytes),
                Granted = g.Sum(a => a.GrantedBytes)
            })
            .ToListAsync(ct);

        foreach (var item in sharedUsed)
        {
            var dept = await db.Departments.IgnoreQueryFilters()
                .FirstOrDefaultAsync(d => d.Id == item.DeptId, ct);
            if (dept != null)
            {
                long used = item.Used >= 0 ? item.Used : 0;
                long granted = item.Granted >= 0 ? item.Granted : 0;
                if (granted > 0 || dept.SharedQuotaBytes < used)
                {
                    dept.SharedQuotaBytes = Math.Max(dept.SharedQuotaBytes, Math.Max(granted, used));
                }
                dept.SharedUsedBytes = used;
            }
        }

        // ── 3. UserStorageQuota.UsedBytes = Σ UsedBytes các phần User ───────────
        var userUsed = await db.QuotaAllocations.IgnoreQueryFilters()
            .Where(a => a.OwnerKind == QuotaOwnerKind.User)
            .GroupBy(a => a.OwnerId)
            .Select(g => new { 
                UserId = g.Key, 
                Used = g.Sum(a => a.UsedBytes),
                Granted = g.Sum(a => a.GrantedBytes)
            })
            .ToListAsync(ct);

        foreach (var item in userUsed)
        {
            var quota = await db.UserStorageQuotas.IgnoreQueryFilters()
                .FirstOrDefaultAsync(q => q.UserId == item.UserId, ct);
            if (quota != null)
            {
                long used = item.Used >= 0 ? item.Used : 0;
                long granted = item.Granted >= 0 ? item.Granted : 0;
                if (granted > 0 || quota.QuotaBytes < used)
                {
                    quota.QuotaBytes = Math.Max(quota.QuotaBytes, Math.Max(granted, used));
                }
                quota.UsedBytes = used;
            }
        }

        // ── 4. Tenant.StorageUsedBytes = Σ UsedBytes các phần Tenant ─────────────
        var tenantUsed = await db.QuotaAllocations.IgnoreQueryFilters()
            .Where(a => a.OwnerKind == QuotaOwnerKind.Tenant)
            .GroupBy(a => a.OwnerId)
            .Select(g => new { TenantId = g.Key, Used = g.Sum(a => a.UsedBytes) })
            .ToListAsync(ct);

        foreach (var item in tenantUsed)
        {
            var tenant = await db.Tenants.IgnoreQueryFilters()
                .FirstOrDefaultAsync(t => t.Id == item.TenantId, ct);
            if (tenant != null)
                tenant.StorageUsedBytes = item.Used >= 0 ? item.Used : 0;
        }

        await db.SaveChangesAsync(ct);
    }
}
