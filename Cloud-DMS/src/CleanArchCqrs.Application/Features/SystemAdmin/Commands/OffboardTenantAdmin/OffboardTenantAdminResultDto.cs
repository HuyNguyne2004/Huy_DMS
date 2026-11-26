namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.OffboardTenantAdmin;

/// <summary>
/// DTO kết quả sau khi thực thi nghiệp vụ Offboard Tenant Admin.
/// </summary>
public sealed record OffboardTenantAdminResultDto(
    Guid TenantId,
    Guid OffboardedAdminId,
    TenantAdminOffboardScenario Scenario,
    bool IsInterimManaged,
    Guid? NewTenantAdminId,
    DateTime? InvitationTokenExpiresAt,
    DateTime CompletedAt,
    string Message
);

