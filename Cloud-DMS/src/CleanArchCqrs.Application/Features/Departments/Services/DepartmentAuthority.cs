using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Departments.Services;

public sealed class DepartmentAuthority : IDepartmentAuthority
{
    private const string Sys = QuotaAccountRoles.SystemAdmin;
    private const string Ten = QuotaAccountRoles.TenantAdmin;

    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public DepartmentAuthority(IApplicationDbContext context, ICurrentUserService currentUserService)
    {
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<bool> IsVacantAsync(Guid departmentId, CancellationToken ct)
        => !await _context.Users.AnyAsync(DepartmentLeadPredicates.IsActiveLeadOf(departmentId), ct);

    public async Task<DepartmentActingRole> GetActingRoleAsync(Guid userId, Guid departmentId, CancellationToken ct)
    {
        var user = await _context.Users.AsNoTracking()
            .Include(u => u.UserRoles).ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.Id == userId, ct);

        if (user == null) return DepartmentActingRole.None;

        var highestRole = QuotaAccountRoles.Resolve(user);

        if (highestRole == QuotaAccountRoles.SystemAdmin)
            return DepartmentActingRole.SystemAdmin;

        if (highestRole == QuotaAccountRoles.DepartmentAdmin && user.IsActive && user.DepartmentId == departmentId)
            return DepartmentActingRole.Lead;

        if (highestRole == QuotaAccountRoles.TenantAdmin && user.IsActive)
        {
            var department = await _context.Departments.AsNoTracking()
                .FirstOrDefaultAsync(d => d.Id == departmentId, ct);

            if (department != null && department.TenantId == user.TenantId)
            {
                var vacant = await IsVacantAsync(departmentId, ct);
                if (vacant)
                    return DepartmentActingRole.InterimTenantAdmin;
            }
        }

        return DepartmentActingRole.None;
    }

    public async Task<DepartmentActingRole> EnsureCanActAsLeadAsync(Guid departmentId, CancellationToken ct)
    {
        var userId = _currentUserService.UserId
            ?? throw new DriveAccessDeniedException(DepartmentAuthorityMessages.NotVacant);

        var role = await GetActingRoleAsync(userId, departmentId, ct);

        if (role == DepartmentActingRole.None)
            throw new DriveAccessDeniedException(DepartmentAuthorityMessages.NotVacant);

        return role;
    }

    public void AddInterimAuditIfNeeded(DepartmentActingRole role, Guid departmentId, string action, string entityName, Guid? entityId, string details)
    {
        if (role != DepartmentActingRole.InterimTenantAdmin)
            return;

        var auditLog = new AuditLog
        {
            Id = Guid.NewGuid(),
            UserId = _currentUserService.UserId,
            TenantId = _currentUserService.TenantId,
            DepartmentId = departmentId,
            Action = action,
            EntityName = entityName,
            EntityId = entityId,
            Details = "[Tạm quản lý] " + details
        };

        _context.AuditLogs.Add(auditLog);
    }

    public async Task<IReadOnlyList<Guid>> GetInterimDepartmentIdsAsync(Guid tenantAdminUserId, CancellationToken ct)
    {
        var user = await _context.Users.AsNoTracking()
            .Include(u => u.UserRoles).ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.Id == tenantAdminUserId, ct);

        if (user == null || !user.IsActive)
            return Array.Empty<Guid>();

        var highestRole = QuotaAccountRoles.Resolve(user);
        if (highestRole != QuotaAccountRoles.TenantAdmin)
            return Array.Empty<Guid>();

        var tenantId = user.TenantId;

        // Get all departments of the same tenant
        var deptIds = await _context.Departments.AsNoTracking()
            .Where(d => d.TenantId == tenantId && d.IsActive)
            .Select(d => d.Id)
            .ToListAsync(ct);

        var result = new List<Guid>();
        foreach (var deptId in deptIds)
        {
            var vacant = await IsVacantAsync(deptId, ct);
            if (vacant)
                result.Add(deptId);
        }

        return result;
    }
}
