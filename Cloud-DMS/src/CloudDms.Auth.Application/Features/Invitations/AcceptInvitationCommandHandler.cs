using System.Text;
using System.Text.Json;
using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Models;
using CloudDms.Auth.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;
namespace CloudDms.Auth.Application.Features.Invitations;
public sealed class AcceptInvitationCommandHandler(IAuthDbContext db, IAuthIdentityStateStore states,
    IPasswordHasher passwords, ICredentialMutationKey keys, IIdentityPublication publication,
    IAuthSessionService sessions, ISecurityReadiness readiness, IProvisioningReadiness provisioning, TimeProvider time) : IRequestHandler<AcceptInvitationCommand, SessionTokens>
{
    public async Task<SessionTokens> Handle(AcceptInvitationCommand request, CancellationToken ct)
    {
        await readiness.AssertReadyAsync(ct);
        if (string.IsNullOrWhiteSpace(request.Token) || request.Token.Length > 2048 || string.IsNullOrEmpty(request.NewPassword)
            || Encoding.UTF8.GetByteCount(request.NewPassword) is < 12 or > 72) throw new InvalidLoginException();
        var hash = ValidateInvitationQueryHandler.TokenHash(request.Token);
        var initial = await db.Invitations.AsNoTracking().SingleOrDefaultAsync(x => x.TokenHash == hash, ct) ?? throw new InvalidLoginException();
        await db.ExecuteIdentityMutationAsync(initial.UserId, async token =>
        {
            var invitation = await db.Invitations.SingleAsync(x => x.Id == initial.Id, token);
            if (invitation.AcceptedAt is not null || invitation.ExpiresAt <= time.GetUtcNow()) throw new InvalidLoginException();
            var identity = await db.Identities.SingleAsync(x => x.UserId == invitation.UserId, token);
            if (!identity.IsActive || identity.Version < 1 || identity.PendingOperationId is not null) throw new SecurityUnavailableException();
            // Auth import cannot substitute for the authenticated DMS provisioning ACK.
            if (!await db.OutboxMessages.AnyAsync(x => x.UserId == identity.UserId && x.Kind == "IdentityProvisioned"
                && x.Version == identity.Version && x.PublishedAt != null && x.ProjectionAppliedAt != null, token)) throw new SecurityUnavailableException();
            await provisioning.AssertReadyAsync(identity.UserId, identity.Version, token);
            var generation = await states.BlockAsync(identity.UserId, invitation.Id, identity.Version, null, token);
            identity.PasswordHash = passwords.Hash(request.NewPassword);
            identity.SessionGeneration = checked(identity.SessionGeneration + 1);
            identity.CredentialVerifiedAt = identity.InvitationAcceptedAt = invitation.AcceptedAt = time.GetUtcNow();
            identity.Ready = true; identity.PendingOperationId = invitation.Id;
            db.OutboxMessages.Add(new AuthOutboxMessage { OperationId = invitation.Id, UserId = identity.UserId,
                Kind = "IdentityProvisioned", Version = identity.Version,
                PayloadHash = keys.Hash("invitation-accept:" + JsonSerializer.Serialize(request)), Result = "{}", CreatedAt = time.GetUtcNow(),
                Payload = JsonSerializer.Serialize(new { schemaVersion = 1, userId = identity.UserId.ToString("N"),
                    active = identity.IsActive, ready = true, identityVersion = identity.Version, sessionGeneration = identity.SessionGeneration,
                    complete = true, generation, operationId = invitation.Id.ToString("N") }) });
            await db.SaveChangesAsync(token); return true;
        }, ct);
        // Session issuance follows the existing DB/Redis publication fence; one-use token replay is denied.
        await publication.PublishAsync(initial.UserId, ct);
        var snapshot = await states.ReadCurrentAsync(initial.UserId, ct);
        await provisioning.AssertReadyAsync(initial.UserId, snapshot.Version, ct);
        return await sessions.CreateAsync(initial.UserId, snapshot, ct);
    }
}
