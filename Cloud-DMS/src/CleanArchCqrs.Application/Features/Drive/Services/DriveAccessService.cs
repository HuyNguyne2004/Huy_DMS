using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Drive.Services;

/// <summary>
/// Default implementation of <see cref="IDriveAccessService"/>.
/// Roles are resolved via <see cref="QuotaAccountRoles.Resolve"/> against the DB user record.
/// </summary>
public sealed class DriveAccessService(
    ICurrentUserService currentUserService,
    IApplicationDbContext db,
    IDepartmentAuthority departmentAuthority) : IDriveAccessService
{
    private const string DeniedMessage = "Bạn không có quyền truy cập Drive này.";

    public async Task<DriveRef> ResolveAsync(DriveKind drive, Guid? departmentId, CancellationToken ct)
    {
        if (!currentUserService.IsAuthenticated || !currentUserService.UserId.HasValue)
            throw new DriveAccessDeniedException(DeniedMessage);

        var userId = currentUserService.UserId.Value;
        var user = await db.Users
            .Include(u => u.UserRoles).ThenInclude(ur => ur.Role)
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId, ct)
            ?? throw new DriveAccessDeniedException(DeniedMessage);

        var role = QuotaAccountRoles.Resolve(user);

        if (drive == DriveKind.Personal)
        {
            // TenantAdmin and SystemAdmin are always denied for Personal drive
            if (role is QuotaAccountRoles.TenantAdmin or QuotaAccountRoles.SystemAdmin)
                throw new DriveAccessDeniedException(DeniedMessage);

            // Only Employee and DepartmentAdmin; owner is the caller themselves
            if (role is not (QuotaAccountRoles.Employee or QuotaAccountRoles.DepartmentAdmin))
                throw new DriveAccessDeniedException(DeniedMessage);

            return new DriveRef(DriveKind.Personal, userId, user.TenantId ?? Guid.Empty, user.DepartmentId);
        }
        else // DepartmentShared
        {
            if (departmentId is null || departmentId == Guid.Empty)
                throw new DriveAccessDeniedException("DepartmentId là bắt buộc cho Drive dùng chung của phòng ban.");

            // SystemAdmin is always denied
            if (role == QuotaAccountRoles.SystemAdmin)
                throw new DriveAccessDeniedException(DeniedMessage);

            // TenantAdmin: allowed only when acting as InterimTenantAdmin for this department
            if (role == QuotaAccountRoles.TenantAdmin)
            {
                await departmentAuthority.EnsureCanActAsLeadAsync(departmentId.Value, ct);
                return new DriveRef(DriveKind.DepartmentShared, departmentId.Value, user.TenantId ?? Guid.Empty, departmentId);
            }

            if (role != QuotaAccountRoles.DepartmentAdmin)
                throw new DriveAccessDeniedException(DeniedMessage);

            if (user.DepartmentId != departmentId)
                throw new DriveAccessDeniedException(DeniedMessage);

            return new DriveRef(DriveKind.DepartmentShared, departmentId.Value, user.TenantId ?? Guid.Empty, departmentId);
        }
    }

    public async Task<DriveRef> ResolveForReadAsync(DriveKind drive, Guid? departmentId, CancellationToken ct)
    {
        if (!currentUserService.IsAuthenticated || !currentUserService.UserId.HasValue)
            throw new DriveAccessDeniedException(DeniedMessage);

        var userId = currentUserService.UserId.Value;
        var user = await db.Users
            .Include(u => u.UserRoles).ThenInclude(ur => ur.Role)
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId, ct)
            ?? throw new DriveAccessDeniedException(DeniedMessage);

        var role = QuotaAccountRoles.Resolve(user);

        if (drive == DriveKind.Personal)
        {
            // TenantAdmin and SystemAdmin are always denied for Personal drive
            if (role is QuotaAccountRoles.TenantAdmin or QuotaAccountRoles.SystemAdmin)
                throw new DriveAccessDeniedException(DeniedMessage);

            // Only Employee and DepartmentAdmin; owner is the caller themselves
            if (role is not (QuotaAccountRoles.Employee or QuotaAccountRoles.DepartmentAdmin))
                throw new DriveAccessDeniedException(DeniedMessage);

            return new DriveRef(DriveKind.Personal, userId, user.TenantId ?? Guid.Empty, user.DepartmentId);
        }
        else // DepartmentShared
        {
            if (departmentId is null || departmentId == Guid.Empty)
                throw new DriveAccessDeniedException("DepartmentId là bắt buộc cho Drive dùng chung của phòng ban.");

            // SystemAdmin always denied
            if (role == QuotaAccountRoles.SystemAdmin)
                throw new DriveAccessDeniedException(DeniedMessage);

            // TenantAdmin: allowed only when acting as InterimTenantAdmin for this department
            if (role == QuotaAccountRoles.TenantAdmin)
            {
                await departmentAuthority.EnsureCanActAsLeadAsync(departmentId.Value, ct);
                return new DriveRef(DriveKind.DepartmentShared, departmentId.Value, user.TenantId ?? Guid.Empty, departmentId);
            }

            // DepartmentAdmin: must belong to same department
            if (role == QuotaAccountRoles.DepartmentAdmin)
            {
                if (user.DepartmentId != departmentId)
                    throw new DriveAccessDeniedException(DeniedMessage);

                return new DriveRef(DriveKind.DepartmentShared, departmentId.Value, user.TenantId ?? Guid.Empty, departmentId);
            }

            // Employee: allowed to read if same department
            if (role == QuotaAccountRoles.Employee)
            {
                if (user.DepartmentId != departmentId)
                    throw new DriveAccessDeniedException(DeniedMessage);

                return new DriveRef(DriveKind.DepartmentShared, departmentId.Value, user.TenantId ?? Guid.Empty, departmentId);
            }

            throw new DriveAccessDeniedException(DeniedMessage);
        }
    }

    public async Task<DriveRef> EnsureCanManageAsync(DriveKind kind, Guid driveOwnerId, CancellationToken ct)
    {
        if (!currentUserService.IsAuthenticated || !currentUserService.UserId.HasValue)
            throw new DriveAccessDeniedException(DeniedMessage);

        var userId = currentUserService.UserId.Value;
        var user = await db.Users
            .Include(u => u.UserRoles).ThenInclude(ur => ur.Role)
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId, ct)
            ?? throw new DriveAccessDeniedException(DeniedMessage);

        var role = QuotaAccountRoles.Resolve(user);

        if (kind == DriveKind.Personal)
        {
            // TenantAdmin and SystemAdmin are always denied for Personal drive management
            if (role is QuotaAccountRoles.TenantAdmin or QuotaAccountRoles.SystemAdmin)
                throw new DriveAccessDeniedException(DeniedMessage);

            if (role is not (QuotaAccountRoles.Employee or QuotaAccountRoles.DepartmentAdmin))
                throw new DriveAccessDeniedException(DeniedMessage);

            if (driveOwnerId != userId)
                throw new DriveAccessDeniedException(DeniedMessage);

            return new DriveRef(DriveKind.Personal, userId, user.TenantId ?? Guid.Empty, user.DepartmentId);
        }
        else // DepartmentShared
        {
            // SystemAdmin always denied
            if (role == QuotaAccountRoles.SystemAdmin)
                throw new DriveAccessDeniedException(DeniedMessage);

            // TenantAdmin: allowed only when acting as InterimTenantAdmin for this department
            if (role == QuotaAccountRoles.TenantAdmin)
            {
                await departmentAuthority.EnsureCanActAsLeadAsync(driveOwnerId, ct);
                return new DriveRef(DriveKind.DepartmentShared, driveOwnerId, user.TenantId ?? Guid.Empty, driveOwnerId);
            }

            if (role != QuotaAccountRoles.DepartmentAdmin)
                throw new DriveAccessDeniedException(DeniedMessage);

            if (user.DepartmentId != driveOwnerId)
                throw new DriveAccessDeniedException(DeniedMessage);

            return new DriveRef(DriveKind.DepartmentShared, driveOwnerId, user.TenantId ?? Guid.Empty, driveOwnerId);
        }
    }
}
