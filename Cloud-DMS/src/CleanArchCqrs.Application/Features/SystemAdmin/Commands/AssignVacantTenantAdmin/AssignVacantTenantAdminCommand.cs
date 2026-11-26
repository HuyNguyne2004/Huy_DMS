using CleanArchCqrs.Application.Common.Models;
using MediatR;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.AssignVacantTenantAdmin;

/// <summary>
/// Command mời Quản trị viên Doanh nghiệp Mới (TenantAdmin) cho Tenant đang khuyết Admin / tiếp quản lâm thời.
/// </summary>
public sealed record AssignVacantTenantAdminCommand(
    Guid TenantId,
    string Email,
    string FirstName,
    string LastName,
    string? PhoneNumber = null,
    string? Note = null
) : IRequest<Result<AssignVacantTenantAdminResultDto>>;

