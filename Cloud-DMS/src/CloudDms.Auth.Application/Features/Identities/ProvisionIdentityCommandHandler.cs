using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Models;
using CloudDms.Auth.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CloudDms.Auth.Application.Features.Identities;

public sealed class ProvisionIdentityCommandHandler(IAuthDbContext db, IAuthIdentityStateStore stateStore)
    : IRequestHandler<ProvisionIdentityCommand, IdentityProvisionResult>
{
    public Task<IdentityProvisionResult> Handle(ProvisionIdentityCommand request, CancellationToken ct)
    {
        if (request.OperationId == Guid.Empty || request.UserId == Guid.Empty || request.Version <= 0
            || string.IsNullOrWhiteSpace(request.NormalizedEmail) || request.NormalizedEmail.Length > 320
            || request.NormalizedEmail != EmailNormalizer.Normalize(request.NormalizedEmail)
            || !System.Net.Mail.MailAddress.TryCreate(request.NormalizedEmail, out var email)
            || email.Address != request.NormalizedEmail)
            throw new ArgumentException("Invalid identity provisioning payload.");

        return db.ExecuteIdentityMutationAsync(request.UserId, async token =>
        {
            var payload = JsonSerializer.Serialize(request);
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
            var operation = await db.OutboxMessages.SingleOrDefaultAsync(x => x.OperationId == request.OperationId, token);
            if (operation is not null)
            {
                if (operation.Kind != "IdentityProvisioned" || operation.PayloadHash != hash)
                    throw new IdentityProvisionConflictException();
                return JsonSerializer.Deserialize<IdentityProvisionResult>(operation.Result)
                    ?? throw new IdentityProvisionConflictException();
            }

            var identity = await db.Identities.SingleOrDefaultAsync(x => x.UserId == request.UserId, token);
            var generation = string.Empty;
            if (identity is null || request.Version > identity.Version)
            {
                if (await db.Identities.AnyAsync(x => x.NormalizedEmail == request.NormalizedEmail
                    && x.UserId != request.UserId, token))
                    throw new IdentityProvisionConflictException();
                if (identity is null)
                {
                    identity = new AuthIdentity { UserId = request.UserId, Ready = false };
                    db.Identities.Add(identity);
                }
                if (identity.PendingOperationId is { } pending)
                {
                    var proof = await db.OutboxMessages.SingleOrDefaultAsync(x => x.OperationId == pending, token);
                    if (proof is null || proof.Kind != "IdentityProvisioned" || proof.UserId != identity.UserId || proof.Version != identity.Version || proof.PublishedAt is not null)
                        throw new CloudDms.Auth.Application.Common.Exceptions.SecurityUnavailableException();
                }
                generation = await stateStore.BlockAsync(request.UserId, request.OperationId, identity.Version, identity.PendingOperationId, token);
                // Thu hồi mọi family cũ trong cùng transaction disable; enable không hạ generation.
                if (!request.IsActive || identity.NormalizedEmail.Length > 0 && identity.NormalizedEmail != request.NormalizedEmail)
                    identity.SessionGeneration = checked(identity.SessionGeneration + 1);
                if (identity.NormalizedEmail.Length > 0 && identity.NormalizedEmail != request.NormalizedEmail)
                {
                    identity.Ready = false;
                    identity.CredentialVerifiedAt = null;
                    identity.InvitationAcceptedAt = null;
                }
                identity.NormalizedEmail = request.NormalizedEmail;
                identity.IsActive = request.IsActive;
                identity.Version = request.Version;
                identity.PendingOperationId = request.OperationId;
            }
            else if (request.Version == identity.Version
                && (identity.NormalizedEmail != request.NormalizedEmail || identity.IsActive != request.IsActive))
                throw new IdentityProvisionConflictException();

            if (request.Invitation is { } grant
                && !await db.Invitations.AnyAsync(x => x.Id == grant.Id, token))
            {
                db.Invitations.Add(new CloudDms.Auth.Domain.Entities.Invitation
                {
                    Id = grant.Id,
                    UserId = request.UserId,
                    TokenHash = grant.TokenHash,
                    Type = grant.Type,
                    ExpiresAt = grant.ExpiresAt
                });
            }
            var result = new IdentityProvisionResult(identity.UserId, identity.Version, identity.Ready);
            db.OutboxMessages.Add(new AuthOutboxMessage
            {
                OperationId = request.OperationId,
                UserId = request.UserId,
                Kind = "IdentityProvisioned",
                PayloadHash = hash,
                // Event cũ vẫn ghi ledger; publication chỉ mang snapshot hiện hành, không credential.
                Payload = JsonSerializer.Serialize(new
                {
                    schemaVersion = 1,
                    userId = identity.UserId.ToString("N"),
                    active = identity.IsActive,
                    ready = identity.Ready,
                    identityVersion = identity.Version,
                    sessionGeneration = identity.SessionGeneration,
                    complete = true,
                    generation, operationId = request.OperationId.ToString("N")
                }),
                Result = JsonSerializer.Serialize(result),
                Version = identity.Version,
                CreatedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync(token);
            return result;
        }, ct);
    }
}
