using MediatR;
namespace CloudDms.Auth.Application.Features.Invitations;
/// <summary>Returned by validate; null means token not found, expired, or used.</summary>
public sealed record ValidateInvitationResult(string Email, string Type, DateTimeOffset ExpiresAt);
public sealed record ValidateInvitationQuery(string Token) : IRequest<ValidateInvitationResult?>;
