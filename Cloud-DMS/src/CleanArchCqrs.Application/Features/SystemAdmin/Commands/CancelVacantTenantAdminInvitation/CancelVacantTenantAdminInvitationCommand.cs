using CleanArchCqrs.Application.Common.Models;
using MediatR;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.CancelVacantTenantAdminInvitation;

/// <summary>
/// Command hủy lời mời Quản trị viên Doanh nghiệp mới đang chờ xử lý của Tenant.
/// </summary>
public sealed record CancelVacantTenantAdminInvitationCommand(
    Guid TenantId
) : IRequest<Result<CancelVacantTenantAdminInvitationResultDto>>;

