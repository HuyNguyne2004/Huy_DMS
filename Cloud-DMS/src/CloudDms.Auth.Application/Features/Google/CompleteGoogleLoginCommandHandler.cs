using System.Text.Json;
using CloudDms.Auth.Application.Common;
using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Models;
using CloudDms.Auth.Application.Features.Invitations;
using CloudDms.Auth.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CloudDms.Auth.Application.Features.Google;
public sealed class CompleteGoogleLoginCommandHandler(
    IAuthDbContext db,
    IGoogleOidcClient provider,
    IGoogleLinkStore store,
    IAuthIdentityStateStore identities,
    IAuthSessionService sessions,
    TimeProvider time,
    GooglePolicyOptions policy,
    ICredentialMutationKey mutationKey,
    IIdentityPublication publication,
    IProvisioningReadiness provisioning,
    // Injected as a guard seam: Google auth must NEVER touch the password lock counter.
    // Tests inject StrictAttempts to enforce this invariant.
    ILoginAttemptStore _loginAttemptStore) : IRequestHandler<CompleteGoogleLoginCommand, SessionTokens>
{
    public async Task<SessionTokens> Handle(CompleteGoogleLoginCommand request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Code) || request.Code.Length > 4096) throw new InvalidLoginException();
        var state = await store.ConsumeStateAsync(request.State, request.CorrelationCookie, ct);
        var google = await provider.ExchangeAndVerifyAsync(request.Code, state.Verifier, state.Nonce, ct);
        if (!google.EmailVerified || google.Issuer != GoogleProof.Issuer || string.IsNullOrWhiteSpace(google.Sub) || google.Sub.Length > 255) throw new InvalidLoginException();

        // Domain allowlist — empty means no restriction
        if (policy.AllowedDomains.Length > 0)
        {
            var domain = google.Email[(google.Email.LastIndexOf('@') + 1)..];
            if (!Array.Exists(policy.AllowedDomains, d => d.Equals(domain, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidLoginException();
        }

        return state.Mode switch
        {
            GoogleLoginMode.Login => await HandleLoginAsync(google, ct),
            GoogleLoginMode.Link => await HandleLinkAsync(google, state.LinkUserId ?? throw new InvalidLoginException(), ct),
            GoogleLoginMode.Invitation => await HandleInvitationAsync(google, state.InvitationToken ?? throw new InvalidLoginException(), ct),
            _ => throw new InvalidLoginException()
        };
    }

    private async Task<SessionTokens> HandleLoginAsync(GoogleIdentity google, CancellationToken ct)
    {
        // Lien ket da co thi la nguon su that: sub la dinh danh on dinh cua Google.
        var link = await db.ExternalIdentities.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Issuer == google.Issuer && x.Subject == google.Sub, ct);
        if (link is not null)
        {
            var linked = await db.Identities.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == link.UserId, ct);
            // CurrentAsync la cong kiem duy nhat: null, !IsActive -> InvalidLoginException;
            // pending/readiness/version lech -> SecurityUnavailableException.
            var linkedSnapshot = await GoogleProof.CurrentAsync(db, identities, linked, ct);
            return await sessions.CreateAsync(linked!.UserId, linkedSnapshot, ct);
        }

        // Chua lien ket: tu lien ket khi email do Google xac minh khop mot tai khoan da ton
        // tai, theo sdd/spec/sso-auth-spec.md. Khong tao tai khoan moi — email khong khop
        // tai khoan nao thi tu choi. EmailVerified da duoc kiem o dau Handle, va trang thai
        // hoat dong do CurrentAsync kiem truoc khi LinkAsync chay.
        var normalizedGoogleEmail = EmailNormalizer.Normalize(google.Email);
        var identity = await db.Identities.AsNoTracking()
            .SingleOrDefaultAsync(x => x.NormalizedEmail == normalizedGoogleEmail, ct);
        if (identity is null) throw new InvalidLoginException();

        // Mot tai khoan chi gan duoc mot Google sub, va mot sub chi gan duoc mot tai khoan.
        await GoogleProof.EnsureNoOtherLinkAsync(db, identity.UserId, google.Issuer, google.Sub, ct);
        var snapshot = await GoogleProof.CurrentAsync(db, identities, identity, ct);
        var challenge = new GoogleLinkChallenge(identity.UserId, identity.NormalizedEmail, google.Issuer, google.Sub, snapshot.Version, snapshot.SessionGeneration);
        await GoogleProof.LinkAsync(db, challenge, time.GetUtcNow(), ct);
        return await sessions.CreateAsync(identity.UserId, snapshot, ct);
    }

    private async Task<SessionTokens> HandleLinkAsync(GoogleIdentity google, Guid userId, CancellationToken ct)
    {
        // The authenticated user's email must match the Google email
        var identity = await db.Identities.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == userId, ct);
        if (identity is null) throw new InvalidLoginException();
        var normalizedGoogleEmail = google.Email.ToUpperInvariant();
        if (identity.NormalizedEmail != normalizedGoogleEmail) throw new InvalidLoginException();

        await GoogleProof.EnsureNoOtherLinkAsync(db, userId, google.Issuer, google.Sub, ct);
        var snapshot = await GoogleProof.CurrentAsync(db, identities, identity, ct);
        var challenge = new GoogleLinkChallenge(identity.UserId, identity.NormalizedEmail, google.Issuer, google.Sub, snapshot.Version, snapshot.SessionGeneration);
        await GoogleProof.LinkAsync(db, challenge, time.GetUtcNow(), ct);
        return await sessions.CreateAsync(identity.UserId, snapshot, ct);
    }

    private async Task<SessionTokens> HandleInvitationAsync(GoogleIdentity google, string invitationToken, CancellationToken ct)
    {
        var hash = TokenHasher.Sha256Hex(invitationToken);
        var initial = await db.Invitations.AsNoTracking()
            .SingleOrDefaultAsync(x => x.TokenHash == hash, ct) ?? throw new InvalidLoginException();

        await db.ExecuteIdentityMutationAsync(initial.UserId, async token =>
        {
            var invitation = await db.Invitations.SingleAsync(x => x.Id == initial.Id, token);
            if (invitation.AcceptedAt is not null || invitation.ExpiresAt <= time.GetUtcNow()) throw new InvalidLoginException();
            var identity = await db.Identities.SingleAsync(x => x.UserId == invitation.UserId, token);
            if (!identity.IsActive || identity.Version < 1 || identity.PendingOperationId is not null) throw new SecurityUnavailableException();
            // DMS must have provisioned the identity before Google invitation acceptance.
            if (!await db.OutboxMessages.AnyAsync(x => x.UserId == identity.UserId && x.Kind == "IdentityProvisioned"
                && x.Version == identity.Version && x.PublishedAt != null && x.ProjectionAppliedAt != null, token)) throw new SecurityUnavailableException();
            await provisioning.AssertReadyAsync(identity.UserId, identity.Version, token);
            var generation = await identities.BlockAsync(identity.UserId, invitation.Id, identity.Version, null, token);
            identity.SessionGeneration = checked(identity.SessionGeneration + 1);
            identity.Ready = true;
            identity.InvitationAcceptedAt = identity.CredentialVerifiedAt = invitation.AcceptedAt = time.GetUtcNow();
            identity.PendingOperationId = invitation.Id;
            await GoogleProof.EnsureNoOtherLinkAsync(db, identity.UserId, google.Issuer, google.Sub, token);
            if (!await db.ExternalIdentities.AnyAsync(x => x.Issuer == google.Issuer && x.Subject == google.Sub && x.UserId == identity.UserId, token))
                db.ExternalIdentities.Add(new ExternalIdentity { Id = Guid.NewGuid(), UserId = identity.UserId, Issuer = google.Issuer, Subject = google.Sub, VerifiedAt = time.GetUtcNow() });
            db.OutboxMessages.Add(new AuthOutboxMessage
            {
                OperationId = invitation.Id, UserId = identity.UserId,
                Kind = "IdentityProvisioned", Version = identity.Version,
                PayloadHash = mutationKey.Hash("invitation-accept-google:" + invitation.Id.ToString("N") + ":" + google.Sub),
                Result = "{}", CreatedAt = time.GetUtcNow(),
                Payload = JsonSerializer.Serialize(new
                {
                    schemaVersion = 1, userId = identity.UserId.ToString("N"),
                    active = identity.IsActive, ready = true, identityVersion = identity.Version,
                    sessionGeneration = identity.SessionGeneration,
                    complete = true, generation, operationId = invitation.Id.ToString("N")
                })
            });
            await db.SaveChangesAsync(token);
            return true;
        }, ct);

        // Session issuance follows the existing publication fence.
        await publication.PublishAsync(initial.UserId, ct);
        var snapshot = await identities.ReadCurrentAsync(initial.UserId, ct);
        await provisioning.AssertReadyAsync(initial.UserId, snapshot.Version, ct);
        return await sessions.CreateAsync(initial.UserId, snapshot, ct);
    }
}
