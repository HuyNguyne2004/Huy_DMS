namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.ResendVacantTenantAdminInvitation;

/// <summary>
/// DTO kết quả sau khi gửi lại thư mời kích hoạt Quản trị viên mới.
/// </summary>
public sealed record ResendVacantTenantAdminInvitationResultDto(
    Guid TenantId,
    string AdminEmail,
    string Status, // "InvitationResent"
    DateTime InvitationExpiresAt,
    string Message
);

