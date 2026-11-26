using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Quota.Services;

/// <summary>
/// Cài đặt <see cref="IQuotaApproverRouting"/>. "Role cao nhất" được viết bằng UserRoles.Any(...) để dịch được sang SQL.
/// </summary>
public sealed class QuotaApproverRouting : IQuotaApproverRouting
{
    private const string Sys = QuotaAccountRoles.SystemAdmin;
    private const string Ten = QuotaAccountRoles.TenantAdmin;
    private const string Dep = QuotaAccountRoles.DepartmentAdmin;
    private const string Emp = QuotaAccountRoles.Employee;

    private readonly IApplicationDbContext _context;

    public QuotaApproverRouting(IApplicationDbContext context) => _context = context;

    public async Task<ApproverScope?> GetScopeAsync(Guid userId, CancellationToken ct)
    {
        var user = await _context.Users.AsNoTracking()
            .Include(u => u.UserRoles).ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.Id == userId && u.IsActive, ct);
        return user == null ? null : ScopeOf(user);
    }

    private static ApproverScope? ScopeOf(User user)
    {
        var role = QuotaAccountRoles.Resolve(user);
        return role is Sys or Ten or Dep
            ? new ApproverScope(user.Id, role, user.TenantId, user.DepartmentId)
            : null;
    }

    public IQueryable<QuotaRequest> ApplyActionableFilter(IQueryable<QuotaRequest> requests, ApproverScope scope)
    {
        var uid = scope.UserId;
        var tenantId = scope.TenantId;
        var deptId = scope.DepartmentId;

        switch (scope.Role)
        {
            case Dep:
                if (deptId == null) return requests.Where(_ => false);
                return requests.Where(r =>
                    r.Status == QuotaRequestStatus.Pending && r.Requester.IsActive && r.RequesterId != uid
                    && r.Requester.DepartmentId == deptId
                    && !r.Requester.UserRoles.Any(ur => ur.Role.Name == Sys || ur.Role.Name == Ten || ur.Role.Name == Dep)
                    && r.Requester.UserRoles.Any(ur => ur.Role.Name == Emp));

            case Ten:
                if (tenantId == null) return requests.Where(_ => false);
                return requests.Where(r =>
                    r.Status == QuotaRequestStatus.Pending && r.Requester.IsActive && r.RequesterId != uid
                    && r.Requester.TenantId == tenantId
                    && (
                        // DepartmentAdmin có phòng ban
                        (r.Requester.DepartmentId != null
                         && !r.Requester.UserRoles.Any(ur => ur.Role.Name == Sys || ur.Role.Name == Ten)
                         && r.Requester.UserRoles.Any(ur => ur.Role.Name == Dep))
                        // Employee: đã leo thang hoặc phòng không có DepartmentAdmin đang hoạt động
                        || (r.Requester.DepartmentId != null
                            && !r.Requester.UserRoles.Any(ur => ur.Role.Name == Sys || ur.Role.Name == Ten || ur.Role.Name == Dep)
                            && r.Requester.UserRoles.Any(ur => ur.Role.Name == Emp)
                            && (r.EscalatedForOverdue
                                || !_context.Users.Any(h => h.IsActive
                                    && h.DepartmentId == r.Requester.DepartmentId
                                    && !h.UserRoles.Any(ur => ur.Role.Name == Sys || ur.Role.Name == Ten)
                                    && h.UserRoles.Any(ur => ur.Role.Name == Dep))))
                        // Employee/DepartmentAdmin không thuộc phòng ban nào
                        || (r.Requester.DepartmentId == null
                            && !r.Requester.UserRoles.Any(ur => ur.Role.Name == Sys || ur.Role.Name == Ten)
                            && r.Requester.UserRoles.Any(ur => ur.Role.Name == Dep || ur.Role.Name == Emp))));

            case Sys:
                return requests.Where(r =>
                    r.Status == QuotaRequestStatus.Pending && r.Requester.IsActive && r.RequesterId != uid
                    && (
                        // TenantAdmin
                        (!r.Requester.UserRoles.Any(ur => ur.Role.Name == Sys)
                         && r.Requester.UserRoles.Any(ur => ur.Role.Name == Ten))
                        // DepartmentAdmin: đã leo thang hoặc tổ chức không có TenantAdmin đang hoạt động
                        || (!r.Requester.UserRoles.Any(ur => ur.Role.Name == Sys || ur.Role.Name == Ten)
                            && r.Requester.UserRoles.Any(ur => ur.Role.Name == Dep)
                            && (r.EscalatedForOverdue
                                || !_context.Users.Any(h => h.IsActive
                                    && h.TenantId == r.Requester.TenantId
                                    && !h.UserRoles.Any(ur => ur.Role.Name == Sys)
                                    && h.UserRoles.Any(ur => ur.Role.Name == Ten))))
                        // Employee: phòng không có DepartmentAdmin và tổ chức không có TenantAdmin đang hoạt động
                        || (r.Requester.DepartmentId != null
                            && !r.Requester.UserRoles.Any(ur => ur.Role.Name == Sys || ur.Role.Name == Ten || ur.Role.Name == Dep)
                            && r.Requester.UserRoles.Any(ur => ur.Role.Name == Emp)
                            && !_context.Users.Any(h => h.IsActive
                                && h.DepartmentId == r.Requester.DepartmentId
                                && !h.UserRoles.Any(ur => ur.Role.Name == Sys || ur.Role.Name == Ten)
                                && h.UserRoles.Any(ur => ur.Role.Name == Dep))
                            && !_context.Users.Any(h => h.IsActive
                                && h.TenantId == r.Requester.TenantId
                                && !h.UserRoles.Any(ur => ur.Role.Name == Sys)
                                && h.UserRoles.Any(ur => ur.Role.Name == Ten)))));

            default:
                return requests.Where(_ => false);
        }
    }

    public Task<bool> CanActAsync(Guid requestId, ApproverScope scope, CancellationToken ct)
        => ApplyActionableFilter(_context.QuotaRequests.Where(r => r.Id == requestId), scope).AnyAsync(ct);

    public async Task<IReadOnlyList<User>> GetEligibleApproversAsync(Guid requestId, CancellationToken ct)
    {
        var requesterTenantId = await _context.QuotaRequests.AsNoTracking()
            .Where(r => r.Id == requestId).Select(r => r.Requester.TenantId).FirstOrDefaultAsync(ct);

        var candidates = await _context.Users.AsNoTracking()
            .Include(u => u.UserRoles).ThenInclude(ur => ur.Role)
            .Where(u => u.IsActive
                        && ((requesterTenantId != null && u.TenantId == requesterTenantId)
                            || u.UserRoles.Any(ur => ur.Role.Name == Sys)))
            .ToListAsync(ct);

        var result = new List<User>();
        foreach (var candidate in candidates)
        {
            var scope = ScopeOf(candidate);
            if (scope != null && await CanActAsync(requestId, scope, ct))
                result.Add(candidate);
        }
        return result;
    }

    public async Task<IReadOnlyList<User>> GetUpperLevelApproversAsync(Guid requestId, CancellationToken ct)
    {
        var requester = (await _context.QuotaRequests.AsNoTracking()
            .Include(r => r.Requester).ThenInclude(u => u.UserRoles).ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(r => r.Id == requestId, ct))?.Requester;
        if (requester == null) return Array.Empty<User>();

        return QuotaAccountRoles.Resolve(requester) switch
        {
            Emp => await ActiveWithHighestRole(Ten, requester.TenantId).ToListAsync(ct),
            Dep => await ActiveWithHighestRole(Sys, null).ToListAsync(ct),
            _ => Array.Empty<User>()
        };
    }

    public async Task<Guid?> ResolvePrimaryApproverIdAsync(User requester, CancellationToken ct)
    {
        var roleNames = await _context.UserRoles.AsNoTracking()
            .Where(ur => ur.UserId == requester.Id).Select(ur => ur.Role.Name).ToListAsync(ct);
        string? role = roleNames.Contains(Sys) ? Sys
            : roleNames.Contains(Ten) ? Ten
            : roleNames.Contains(Dep) ? Dep
            : roleNames.Contains(Emp) ? Emp
            : null;

        if (role == Emp && requester.DepartmentId != null)
        {
            var head = await EarliestAsync(ActiveWithHighestRole(Dep, requester.TenantId)
                .Where(u => u.DepartmentId == requester.DepartmentId), ct);
            if (head != null) return head;
        }
        if (role is Emp or Dep && requester.TenantId != null)
        {
            var tenantAdmin = await EarliestAsync(ActiveWithHighestRole(Ten, requester.TenantId), ct);
            if (tenantAdmin != null) return tenantAdmin;
        }
        if (role is Emp or Dep or Ten)
            return await EarliestAsync(ActiveWithHighestRole(Sys, null), ct);
        return null;
    }

    private static async Task<Guid?> EarliestAsync(IQueryable<User> users, CancellationToken ct)
        => await users.OrderBy(u => u.CreatedAt).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);

    /// <summary>Người dùng đang hoạt động có role cao nhất đúng bằng <paramref name="role"/> (lọc theo tenant nếu cần).</summary>
    private IQueryable<User> ActiveWithHighestRole(string role, Guid? tenantId)
    {
        var users = _context.Users.AsNoTracking().Where(u => u.IsActive);
        switch (role)
        {
            case Sys:
                return users.Where(u => u.UserRoles.Any(ur => ur.Role.Name == Sys));
            case Ten:
                return users.Where(u => u.TenantId == tenantId
                    && !u.UserRoles.Any(ur => ur.Role.Name == Sys)
                    && u.UserRoles.Any(ur => ur.Role.Name == Ten));
            default:
                // Dùng DepartmentLeadPredicates để đảm bảo logic nhất quán với IDepartmentAuthority
                return _context.Users.AsNoTracking().Where(DepartmentLeadPredicates.IsActiveLeadInTenant(tenantId));
        }
    }
}
