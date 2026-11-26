namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.CancelVacantTenantAdminInvitation;

/// <summary>
/// DTO kết quả sau khi hủy lời mời Quản trị viên Doanh nghiệp mới.
/// </summary>
public sealed record CancelVacantTenantAdminInvitationResultDto(
    Guid TenantId,
    string Message
);

