using System.Linq.Expressions;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Entities;

namespace CleanArchCqrs.Application.Features.Departments.Services;

public enum DepartmentActingRole { None, Lead, InterimTenantAdmin, SystemAdmin }

public interface IDepartmentAuthority
{
    Task<bool> IsVacantAsync(Guid departmentId, CancellationToken ct);
    Task<DepartmentActingRole> GetActingRoleAsync(Guid userId, Guid departmentId, CancellationToken ct);

    /// <summary>
    /// Uses <see cref="Common.Interfaces.ICurrentUserService.UserId"/>;
    /// throws <see cref="Drive.Services.DriveAccessDeniedException"/>(<see cref="DepartmentAuthorityMessages.NotVacant"/>)
    /// if role is None.
    /// </summary>
    Task<DepartmentActingRole> EnsureCanActAsLeadAsync(Guid departmentId, CancellationToken ct);

    /// <summary>
    /// Prefixes "[Tạm quản lý] " to details and adds an AuditLog when role == InterimTenantAdmin.
    /// Does NOT call SaveChanges.
    /// </summary>
    void AddInterimAuditIfNeeded(DepartmentActingRole role, Guid departmentId, string action, string entityName, Guid? entityId, string details);

    Task<IReadOnlyList<Guid>> GetInterimDepartmentIdsAsync(Guid tenantAdminUserId, CancellationToken ct);
}

/// <summary>
/// Shared EF-translatable predicates for "phòng đang có Trưởng phòng đang hoạt động".
/// Used by <see cref="IDepartmentAuthority"/> and <see cref="QuotaApproverRouting"/>.
/// </summary>
public static class DepartmentLeadPredicates
{
    private const string Sys = QuotaAccountRoles.SystemAdmin;
    private const string Ten = QuotaAccountRoles.TenantAdmin;
    private const string Dep = QuotaAccountRoles.DepartmentAdmin;

    /// <summary>
    /// Returns an EF-translatable expression: user IsActive, highest role == DepartmentAdmin,
    /// and DepartmentId == <paramref name="departmentId"/>.
    /// </summary>
    public static Expression<Func<User, bool>> IsActiveLeadOf(Guid departmentId) =>
        u => u.IsActive
             && u.DepartmentId == departmentId
             && !u.UserRoles.Any(ur => ur.Role.Name == Sys || ur.Role.Name == Ten)
             && u.UserRoles.Any(ur => ur.Role.Name == Dep);

    /// <summary>
    /// Returns an EF-translatable expression: user IsActive, highest role == DepartmentAdmin,
    /// TenantId == <paramref name="tenantId"/> (no department filter).
    /// Used by <see cref="QuotaApproverRouting"/> to find all leads in a tenant.
    /// </summary>
    public static Expression<Func<User, bool>> IsActiveLeadInTenant(Guid? tenantId) =>
        u => u.IsActive
             && u.TenantId == tenantId
             && !u.UserRoles.Any(ur => ur.Role.Name == Sys || ur.Role.Name == Ten)
             && u.UserRoles.Any(ur => ur.Role.Name == Dep);
}
