using CleanArchCqrs.Application.Common.Models;
using MediatR;

namespace CleanArchCqrs.Application.Features.TenantAdmin.Commands.AssignVacantDepartmentLead;

/// <summary>
/// Command bổ nhiệm Trưởng phòng cho Phòng ban Khuyết Lead & chuyển giao Kho tài liệu tạm giữ nguyên trạng.
/// TenantAdmin chỉ có quyền bàn giao nguyên trạng (không tùy chỉnh quota cá nhân).
/// </summary>
public record AssignVacantDepartmentLeadCommand(
    Guid TenantId,
    Guid DepartmentId,
    Guid? TargetUserId = null,
    string? NewAdminEmail = null,
    string? NewAdminFirstName = null,
    string? NewAdminLastName = null,
    string? NewAdminPhoneNumber = null,
    Guid? HandoverFolderId = null
) : IRequest<Result<AssignVacantDepartmentLeadResultDto>>;
