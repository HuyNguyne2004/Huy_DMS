using CleanArchCqrs.Application.Common.Services;

namespace CleanArchCqrs.Application.Common.Interfaces;

public interface IAuthIdentityClient
{
    /// <summary>
    /// Provisions (create/update/deactivate) a user identity in Auth service.
    /// Same operationId must be used on retries for idempotency.
    /// </summary>
    Task ProvisionAsync(Guid operationId, Guid userId, string email, bool active, long version, CancellationToken ct, PendingInvitation? invitation = null);

    /// <summary>
    /// Resets the password for a user identity in Auth service.
    /// </summary>
    Task ResetPasswordAsync(Guid operationId, Guid userId, string newPassword, CancellationToken ct);

    /// <summary>
    /// Checks whether an operation has already been applied (idempotency check).
    /// </summary>
    Task<bool> IsAppliedAsync(Guid operationId, Guid userId, CancellationToken ct);

    /// <summary>
    /// Whether the user has activated their account (accepted the invitation). DMS does not track this —
    /// it never writes EmailConfirmed/LastLoginAt — so Auth is the only source of truth. Throws when the
    /// answer cannot be obtained, because callers must not infer "never activated" from a failed lookup.
    /// </summary>
    Task<bool> IsActivatedAsync(Guid userId, CancellationToken ct);
}
