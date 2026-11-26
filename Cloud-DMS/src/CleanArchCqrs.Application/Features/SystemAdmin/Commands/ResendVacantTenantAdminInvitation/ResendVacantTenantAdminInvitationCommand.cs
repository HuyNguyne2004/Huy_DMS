using CleanArchCqrs.Application.Common.Models;
using MediatR;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.ResendVacantTenantAdminInvitation;

/// <summary>
/// Command gửi lại email mời kích hoạt cho Quản trị viên Doanh nghiệp mới của Tenant đang khuyết Admin.
/// </summary>
public sealed record ResendVacantTenantAdminInvitationCommand(
    Guid TenantId
) : IRequest<Result<ResendVacantTenantAdminInvitationResultDto>>;

