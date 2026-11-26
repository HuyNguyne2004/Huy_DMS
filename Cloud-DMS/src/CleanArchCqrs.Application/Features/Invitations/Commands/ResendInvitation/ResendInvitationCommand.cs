using CleanArchCqrs.Application.Common.Models;
using MediatR;

namespace CleanArchCqrs.Application.Features.Invitations.Commands.ResendInvitation;

public sealed record ResendInvitationCommand(
    Guid TargetUserId
) : IRequest<Result<ResendInvitationResultDto>>;

public sealed record ResendInvitationResultDto(
    Guid TargetUserId,
    string Email,
    DateTime NewExpiresAt,
    string Message
);
