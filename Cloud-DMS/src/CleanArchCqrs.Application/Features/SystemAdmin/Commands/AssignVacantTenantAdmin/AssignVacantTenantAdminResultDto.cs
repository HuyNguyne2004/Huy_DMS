namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.AssignVacantTenantAdmin;

/// <summary>
/// DTO kết quả sau khi phát hành lời mời cho Quản trị viên Doanh nghiệp mới.
/// </summary>
public sealed record AssignVacantTenantAdminResultDto(
    Guid TenantId,
    string TenantCode,
    Guid NewAdminUserId,
    string NewAdminEmail,
    string NewAdminFullName,
    string Status, // "InvitationSent"
    DateTime InvitationExpiresAt,
    string Message
);

