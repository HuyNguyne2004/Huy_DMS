using System.Text.Json;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CloudDms.Auth.Application.Features.Identities;
public sealed class ResetIdentityPasswordCommandHandler(IAuthDbContext db, IAuthIdentityStateStore states,
    IPasswordHasher passwords, ICredentialMutationKey key, TimeProvider time) : IRequestHandler<ResetIdentityPasswordCommand, IdentityProvisionResult>
{
    public Task<IdentityProvisionResult> Handle(ResetIdentityPasswordCommand request, CancellationToken ct)
    {
        if (request.OperationId == Guid.Empty || request.UserId == Guid.Empty || string.IsNullOrEmpty(request.NewPassword)
            || System.Text.Encoding.UTF8.GetByteCount(request.NewPassword) is < 12 or > 72)
            throw new ArgumentException("Invalid credential reset.");
        return db.ExecuteIdentityMutationAsync(request.UserId, async token =>
        {
            // HMAC with a deployment secret, never a password-derived unkeyed digest or plaintext ledger.
            var hash = key.Hash("credential-reset:" + JsonSerializer.Serialize(request));
            var existing = await db.OutboxMessages.SingleOrDefaultAsync(x => x.OperationId == request.OperationId, token);
            if (existing is not null)
            {
                if (existing.Kind != "IdentityProvisioned" || existing.UserId != request.UserId || existing.PayloadHash != hash)
                    throw new IdentityProvisionConflictException();
                return JsonSerializer.Deserialize<IdentityProvisionResult>(existing.Result) ?? throw new IdentityProvisionConflictException();
            }
            var identity = await db.Identities.SingleOrDefaultAsync(x => x.UserId == request.UserId, token) ?? throw new KeyNotFoundException();
            // A pending identity mutation must be published first; reset cannot bypass its publication fence.
            if (identity.PendingOperationId is not null) throw new SecurityUnavailableException();
            var generation = await states.BlockAsync(identity.UserId, request.OperationId, identity.Version, null, token);
            identity.PasswordHash = passwords.Hash(request.NewPassword);
            identity.SessionGeneration = checked(identity.SessionGeneration + 1);
            // A service-admin credential reset does not prove ownership of a newly changed email.
            // Preserve the existing verification gate; invitation/proof acceptance establishes readiness.
            identity.CredentialVerifiedAt = time.GetUtcNow(); identity.PendingOperationId = request.OperationId;
            var result = new IdentityProvisionResult(identity.UserId, identity.Version, identity.Ready);
            db.OutboxMessages.Add(new AuthOutboxMessage { OperationId = request.OperationId, UserId = identity.UserId,
                Kind = "IdentityProvisioned", Version = identity.Version, PayloadHash = hash, Result = JsonSerializer.Serialize(result), CreatedAt = time.GetUtcNow(),
                Payload = JsonSerializer.Serialize(new { schemaVersion = 1, userId = identity.UserId.ToString("N"), active = identity.IsActive,
                    ready = identity.Ready, identityVersion = identity.Version, sessionGeneration = identity.SessionGeneration,
                    complete = true, generation, operationId = request.OperationId.ToString("N") }) });
            await db.SaveChangesAsync(token); return result;
        }, ct);
    }
}
