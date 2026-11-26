using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Quota.Services;

/// <summary>
/// Employee → target User, nguồn Department; DepartmentAdmin → target Department, nguồn Tenant;
/// TenantAdmin → target Tenant, không có nguồn. Entity target mặc định được load có tracking.
/// </summary>
public class QuotaSourceResolver : IQuotaSourceResolver
{
    private const string NoDepartmentMessage =
        "Tài khoản của bạn chưa thuộc phòng ban nào nên chưa thể gửi yêu cầu tăng quota.";

    private readonly IApplicationDbContext _context;

    public QuotaSourceResolver(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<Result<QuotaSource>> ResolveAsync(User requester, CancellationToken ct, bool tracking = true)
    {
        var role = QuotaAccountRoles.Resolve(requester);

        if (role == QuotaAccountRoles.SystemAdmin)
        {
            return Result<QuotaSource>.Failure("Không thể tăng quota cho tài khoản SystemAdmin.");
        }

        if (role == QuotaAccountRoles.TenantAdmin)
        {
            if (!requester.TenantId.HasValue)
            {
                return Result<QuotaSource>.Failure("Tài khoản TenantAdmin không gắn với tổ chức (Tenant) nào.");
            }

            var tenants = tracking ? _context.Tenants : _context.Tenants.AsNoTracking();
            var tenant = await tenants.FirstOrDefaultAsync(t => t.Id == requester.TenantId.Value, ct);
            if (tenant == null)
            {
                return Result<QuotaSource>.Failure("Tổ chức (Tenant) không tồn tại.");
            }

            return Result<QuotaSource>.Success(new QuotaSource(
                QuotaOwnerKind.Tenant, tenant.Id, tenant.StorageQuotaBytes, null, null, null));
        }

        if (!requester.DepartmentId.HasValue)
        {
            return Result<QuotaSource>.Failure(NoDepartmentMessage);
        }

        var departmentId = requester.DepartmentId.Value;

        if (role == QuotaAccountRoles.DepartmentAdmin)
        {
            var departments = tracking ? _context.Departments : _context.Departments.AsNoTracking();
            var department = await departments.FirstOrDefaultAsync(d => d.Id == departmentId, ct);
            if (department == null)
            {
                return Result<QuotaSource>.Failure("Phòng ban không tồn tại.");
            }

            var tenantId = department.TenantId;
            var tenantRemaining = await GetRemainingAsync(QuotaOwnerKind.Tenant, tenantId, ct);
            return Result<QuotaSource>.Success(new QuotaSource(
                QuotaOwnerKind.Department, department.Id, department.QuotaBytes,
                QuotaOwnerKind.Tenant, tenantId, tenantRemaining));
        }

        var userQuotas = tracking ? _context.UserStorageQuotas : _context.UserStorageQuotas.AsNoTracking();
        var userQuota = await userQuotas.FirstOrDefaultAsync(q => q.UserId == requester.Id, ct);
        if (userQuota == null)
        {
            return Result<QuotaSource>.Failure("Người yêu cầu chưa được phân bổ hạn mức lưu trữ cá nhân.");
        }

        var departmentRemaining = await GetRemainingAsync(QuotaOwnerKind.Department, departmentId, ct);
        return Result<QuotaSource>.Success(new QuotaSource(
            QuotaOwnerKind.User, requester.Id, userQuota.QuotaBytes,
            QuotaOwnerKind.Department, departmentId, departmentRemaining));
    }

    public async Task<long> GetRemainingAsync(QuotaOwnerKind kind, Guid ownerId, CancellationToken ct)
    {
        var allocations = await _context.QuotaAllocations
            .AsNoTracking()
            .Where(a => a.OwnerKind == kind && a.OwnerId == ownerId)
            .ToListAsync(ct);
        return Math.Max(0, allocations.Sum(a => a.GrantedBytes - a.AllocatedToChildrenBytes));
    }
}
