using CleanArchCqrs.Application.Common.Models;
using MediatR;

namespace CleanArchCqrs.Application.Features.TenantAdmin.Commands.OffboardDepartmentAdmin;

public enum DepartmentAdminOffboardScenario
{
    InviteNewLead = 1,
    DesignatedEmployee = 2,
    InterimHold = 3
}

public record OffboardDepartmentAdminCommand(
    Guid TenantId,
    Guid DepartmentAdminId,
    Guid? TargetUserId = null,
    string? NewAdminEmail = null,
    string? NewAdminFirstName = null,
    string? NewAdminLastName = null,
    string? NewAdminPhoneNumber = null,
    string? HandoverReason = null,
    DepartmentAdminOffboardScenario? Scenario = null
) : IRequest<Result<OffboardDepartmentAdminResultDto>>;
