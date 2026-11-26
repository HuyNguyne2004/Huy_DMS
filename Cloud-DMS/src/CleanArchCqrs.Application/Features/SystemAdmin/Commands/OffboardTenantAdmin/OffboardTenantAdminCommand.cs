using CleanArchCqrs.Application.Common.Models;
using MediatR;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.OffboardTenantAdmin;

/// <summary>
/// Command vô hiệu hóa Quản trị viên Doanh nghiệp (TenantAdmin) và chuyển giao quyền lực.
/// </summary>
public record OffboardTenantAdminCommand(
    Guid TenantId,
    Guid TenantAdminId,
    TenantAdminOffboardScenario Scenario = TenantAdminOffboardScenario.InterimTakeover,
    string? NewAdminEmail = null,
    string? NewAdminFirstName = null,
    string? NewAdminLastName = null,
    string? NewAdminPhoneNumber = null,
    Guid? ReassignedUserId = null,
    string? Reason = null,
    string? ScenarioRaw = null
) : IRequest<Result<OffboardTenantAdminResultDto>>
{
    /// <summary>
    /// Kịch bản đã được phân giải an toàn từ ScenarioRaw (chuỗi Client gửi) hoặc Enum Scenario.
    /// </summary>
    public TenantAdminOffboardScenario ResolvedScenario =>
        !string.IsNullOrWhiteSpace(ScenarioRaw) && TenantAdminOffboardScenarioParser.TryParse(ScenarioRaw, out var parsed)
            ? parsed
            : Scenario;
}
