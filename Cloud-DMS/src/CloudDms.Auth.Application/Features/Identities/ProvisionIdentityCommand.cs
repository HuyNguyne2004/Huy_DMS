using MediatR;
namespace CloudDms.Auth.Application.Features.Identities;
/// <summary>Invitation data forwarded from DMS; Type ∈ {TenantAdminInvitation, DepartmentAdminInvitation, EmployeeInvitation}.</summary>
public sealed record InvitationGrant(Guid Id, string TokenHash, string Type, DateTimeOffset ExpiresAt);
public sealed record ProvisionIdentityCommand(Guid OperationId, Guid UserId, string NormalizedEmail, bool IsActive, long Version, InvitationGrant? Invitation = null) : IRequest<IdentityProvisionResult>;
public sealed record IdentityProvisionResult(Guid UserId, long Version, bool Ready);
public sealed class IdentityProvisionConflictException : Exception
{
    public IdentityProvisionConflictException() : base("Identity provisioning conflicts with durable state.") { }
}
