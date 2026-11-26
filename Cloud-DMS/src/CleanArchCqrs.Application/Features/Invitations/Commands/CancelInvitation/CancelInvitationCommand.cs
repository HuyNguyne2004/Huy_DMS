using CleanArchCqrs.Application.Common.Models;
using MediatR;

namespace CleanArchCqrs.Application.Features.Invitations.Commands.CancelInvitation;

public sealed record CancelInvitationCommand(
    Guid TargetUserId
) : IRequest<Result<CancelInvitationResultDto>>;

public sealed record CancelInvitationResultDto(
    Guid TargetUserId,
    string Email,
    string CleanupAction, // "HARD_DELETED" hoặc "UNLINKED_FORMER_EMPLOYEE"
    string Message
);
