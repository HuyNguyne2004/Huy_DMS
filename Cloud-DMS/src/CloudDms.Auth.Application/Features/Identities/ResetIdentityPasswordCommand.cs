using MediatR;
namespace CloudDms.Auth.Application.Features.Identities;
public sealed record ResetIdentityPasswordCommand(Guid OperationId, Guid UserId, string NewPassword) : IRequest<IdentityProvisionResult>;
