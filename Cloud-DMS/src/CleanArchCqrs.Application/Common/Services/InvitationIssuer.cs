using System.Security.Cryptography;
using System.Text;
using CleanArchCqrs.Domain.Entities;

namespace CleanArchCqrs.Application.Common.Services;

/// <summary>
/// Issues an invitation for a user: generates a 32-byte cryptographically random token,
/// computes its SHA-256 hex hash, enqueues Auth provisioning with the hash (never the raw token),
/// and returns the raw token for inclusion in the invitation email link.
/// DMS does not persist invitation tokens; Auth owns the Invitation table.
/// </summary>
public interface IInvitationIssuer
{
    /// <summary>
    /// Returns the raw (unhashed) token to embed in the email link.
    /// Type must be one of: TenantAdminInvitation, DepartmentAdminInvitation, EmployeeInvitation.
    /// </summary>
    Task<string> IssueAsync(User user, string type, TimeSpan lifetime, CancellationToken ct);
}

/// <summary>No-op implementation for contexts that do not need invitation sync (e.g., test helpers).</summary>
public sealed class NoOpInvitationIssuer : IInvitationIssuer
{
    public Task<string> IssueAsync(User user, string type, TimeSpan lifetime, CancellationToken ct)
        => Task.FromResult(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant());
}

/// <summary>Production implementation backed by IIdentitySync.</summary>
public sealed class InvitationIssuer : IInvitationIssuer
{
    private readonly IIdentitySync _identitySync;

    public InvitationIssuer(IIdentitySync identitySync)
    {
        _identitySync = identitySync;
    }

    public async Task<string> IssueAsync(User user, string type, TimeSpan lifetime, CancellationToken ct)
    {
        var rawBytes = RandomNumberGenerator.GetBytes(32);
        var rawToken = Convert.ToHexString(rawBytes).ToLowerInvariant();
        var tokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken))).ToLowerInvariant();
        var invitation = new PendingInvitation(Guid.NewGuid(), tokenHash, type, DateTimeOffset.UtcNow + lifetime);
        await _identitySync.EnqueueProvisionAsync(user, ct, invitation);
        return rawToken;
    }
}
