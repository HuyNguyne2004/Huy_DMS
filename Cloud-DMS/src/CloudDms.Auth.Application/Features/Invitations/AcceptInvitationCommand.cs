using CloudDms.Auth.Application.Common.Models;
using MediatR;
namespace CloudDms.Auth.Application.Features.Invitations;
public sealed record AcceptInvitationCommand(string Token, string NewPassword) : IRequest<SessionTokens>;
