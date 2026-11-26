using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Domain.Entities;

namespace CleanArchCqrs.Application.Features.Invitations.Common;

/// <summary>
/// Scope Guard chống IDOR cho tính năng quản lý vòng đời lời mời (Invitation Lifecycle).
/// Bảo vệ ranh giới Tenant, Department và cấp bậc quyền giữa SystemAdmin, TenantAdmin, DepartmentAdmin.
/// </summary>
public static class InvitationScopeGuard
{
    public static Result ValidateScope(ICurrentUserService caller, User targetUser, string targetRole)
    {
        if (caller == null || !caller.IsAuthenticated || !caller.UserId.HasValue)
        {
            return Result.Failure("Bạn chưa đăng nhập vào hệ thống.");
        }

        var callerRole = caller.Role;
        if (callerRole != "SystemAdmin" && callerRole != "TenantAdmin" && callerRole != "DepartmentAdmin")
        {
            return Result.Failure("Bạn không có quyền quản lý lời mời trong hệ thống.");
        }

        // EARS-07A / EARS-13A: Đặc quyền Originator - Người phát hành lời mời ban đầu có quyền quản lý
        if (targetUser.CreatedByUserId.HasValue && targetUser.CreatedByUserId.Value == caller.UserId.Value)
        {
            return Result.Success();
        }

        // EARS-07B / EARS-13D: SystemAdmin có quyền tối cao toàn hệ thống
        if (callerRole == "SystemAdmin")
        {
            return Result.Success();
        }

        // EARS-04 / EARS-07B / EARS-13C: TenantAdmin nội bộ Tenant
        if (callerRole == "TenantAdmin")
        {
            if (!caller.TenantId.HasValue || targetUser.TenantId != caller.TenantId.Value)
            {
                return Result.Failure("Bạn chỉ có quyền quản lý lời mời trong nội bộ tổ chức của mình.");
            }

            // TenantAdmin không được quản lý SystemAdmin hoặc TenantAdmin khác
            if (targetRole == "SystemAdmin" || targetRole == "TenantAdmin")
            {
                return Result.Failure("Bạn chỉ có quyền quản lý lời mời trong nội bộ tổ chức của mình.");
            }

            return Result.Success();
        }

        // EARS-05 / EARS-07B / EARS-13B: DepartmentAdmin nội bộ Phòng ban
        if (callerRole == "DepartmentAdmin")
        {
            if (!caller.TenantId.HasValue || targetUser.TenantId != caller.TenantId.Value ||
                !caller.DepartmentId.HasValue || targetUser.DepartmentId != caller.DepartmentId.Value)
            {
                return Result.Failure("Bạn chỉ có quyền quản lý lời mời nhân viên trong phòng ban của mình.");
            }

            // DepartmentAdmin chỉ được quản lý nhân viên (Employee)
            if (targetRole != "Employee")
            {
                return Result.Failure("Bạn chỉ có quyền quản lý lời mời nhân viên trong phòng ban của mình.");
            }

            return Result.Success();
        }

        return Result.Failure("Bạn không có quyền quản lý lời mời này do không phải người tạo hoặc không có thẩm quyền quản lý đối tượng này.");
    }
}
