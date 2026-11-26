using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Models;
using CloudDms.Auth.Domain.Entities;
using CloudDms.Auth.Infrastructure.Persistence;
using CloudDms.Auth.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace CloudDms.Auth.Infrastructure.Services;

public sealed class AuthSessionService(AuthDbContext db, ISessionStateStore stateStore, IAccessTokenIssuer issuer, TimeProvider time, IAuthIdentityStateStore identityStore)
    : IAuthSessionService
{
    public Task<SessionTokens> CreateAsync(Guid userId, CancellationToken ct) => CreateCoreAsync(userId, null, ct);
    public Task<SessionTokens> CreateAsync(Guid userId, AuthIdentityState expectedIdentity, CancellationToken ct) => CreateCoreAsync(userId, expectedIdentity, ct);
    private async Task<SessionTokens> CreateCoreAsync(Guid userId, AuthIdentityState? expectedIdentity, CancellationToken ct)
    {
        await using var guard = await AuthMutationGuard.AcquireAsync(db, false, ct);
        var sessionId = Guid.NewGuid(); await guard.LockSessionAsync(sessionId, ct);
        db.ChangeTracker.Clear();
        var operationId = Guid.NewGuid(); var now = NormalizeTimestamp(time.GetUtcNow()); var refresh = Generate();
        SessionState state;
        await using (var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct))
        {
            var identity = await db.Identities.FromSqlInterpolated($"SELECT * FROM Identities WHERE UserId={userId} FOR UPDATE").SingleOrDefaultAsync(ct);
            if (identity?.PendingOperationId is not null) throw new SecurityUnavailableException();
            if (identity is null || !identity.IsActive || !identity.Ready) throw new InvalidRefreshTokenException();
            if (expectedIdentity is not null && (expectedIdentity.UserId != userId || !expectedIdentity.IsActive || !expectedIdentity.Ready
                || expectedIdentity.Version != identity.Version || expectedIdentity.SessionGeneration != identity.SessionGeneration)) throw new SecurityUnavailableException();
            if (!await CurrentIdentityActiveAsync(identity, ct)) throw new InvalidRefreshTokenException();
            var blocked = await stateStore.BlockAsync(new SessionBlockContext(sessionId, operationId, userId, 0), ct);
            var session = new AuthSession { SessionId = sessionId, UserId = userId, CreatedAt = now,
                AbsoluteExpiresAt = now.AddDays(7), IsActive = true, Version = 1, PendingOperationId = operationId, SessionGeneration = identity.SessionGeneration };
            db.Sessions.Add(session); db.RefreshCredentials.Add(Credential(session, refresh, now));
            state = State(session, operationId) with { Generation = blocked.Generation }; AddOutbox(state, now);
            await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct);
        }
        await AuthSessionOutboxPublisher.PublishHeldAsync(db, stateStore, state, now, ct);
        return new SessionTokens(issuer.Issue(userId, sessionId, now), refresh, state.ExpiresAt) { UserId = userId };
    }

    public Task<SessionTokens> RotateAsync(string refreshToken, CancellationToken ct) => MutateAsync(refreshToken, false, ct);
    public async Task RevokeAsync(string refreshToken, CancellationToken ct) => await MutateAsync(refreshToken, true, ct);

    private async Task<SessionTokens> MutateAsync(string refreshToken, bool revoke, CancellationToken ct)
    {
        var hash = Hash(refreshToken);
        await using var guard = await AuthMutationGuard.AcquireAsync(db, false, ct);
        db.ChangeTracker.Clear();
        var credentialId = await db.RefreshCredentials.AsNoTracking().Where(x => x.TokenHash == hash)
            .Select(x => new { x.SessionId, x.Id }).SingleOrDefaultAsync(ct);
        if (credentialId is null) throw new InvalidRefreshTokenException();
        await guard.LockSessionAsync(credentialId.SessionId, ct);
        var now = NormalizeTimestamp(time.GetUtcNow()); var operationId = Guid.NewGuid(); string next = string.Empty;
        SessionState state; bool invalid; bool reused;
        await using (var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct))
        {
            var session = await db.Sessions.FromSqlInterpolated($"SELECT * FROM Sessions WHERE SessionId={credentialId.SessionId} FOR UPDATE").SingleAsync(ct);
            if (session.PendingOperationId is not null) throw new SecurityUnavailableException();
            var credential = await db.RefreshCredentials.SingleAsync(x => x.Id == credentialId.Id, ct);
            reused = !revoke && credential.UsedAt is not null;
            var identity = await db.Identities.FromSqlInterpolated($"SELECT * FROM Identities WHERE UserId={session.UserId} FOR UPDATE").SingleAsync(ct);
            if (identity.PendingOperationId is not null) throw new SecurityUnavailableException();
            var projectedIdentityActive = await CurrentIdentityActiveAsync(identity, ct);
            invalid = !session.IsActive || session.AbsoluteExpiresAt <= now || credential.ExpiresAt <= now
                || credential.UsedAt is not null || !identity.IsActive || !identity.Ready || !projectedIdentityActive
                || session.SessionGeneration != identity.SessionGeneration;
            var blocked = await stateStore.BlockAsync(new SessionBlockContext(session.SessionId, operationId, session.UserId, session.Version), ct);
            invalid |= blocked.IsExpired || !blocked.WasActive;
            credential.UsedAt ??= now;
            if (revoke || invalid) session.IsActive = false;
            else
            {
                next = Generate(); db.RefreshCredentials.Add(Credential(session, next, now));
            }
            session.Version++; session.PendingOperationId = operationId;
            state = State(session, operationId) with { Generation = blocked.Generation }; AddOutbox(state, now);
            await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct);
        }
        await AuthSessionOutboxPublisher.PublishHeldAsync(db, stateStore, state, now, ct);
        if (reused) Application.Common.Diagnostics.SecurityTelemetry.SessionReuse.Add(1);
        if (!revoke && invalid) throw new InvalidRefreshTokenException();
        return new SessionTokens(revoke ? new AccessTokenResult(string.Empty, now) : issuer.Issue(state.UserId, state.SessionId, now), next, state.ExpiresAt) { UserId = state.UserId };
    }

    internal static SessionState State(AuthSession session, Guid operationId) =>
        new(session.UserId, session.SessionId, session.IsActive, session.AbsoluteExpiresAt, session.Version) { OperationId = operationId, SessionGeneration = session.SessionGeneration };

    // MySQL datetime(6): DB, outbox và Redis cùng độ chính xác microsecond.
    internal static DateTimeOffset NormalizeTimestamp(DateTimeOffset value) => value.ToUniversalTime().AddTicks(-(value.Ticks % 10));

    private async Task<bool> CurrentIdentityActiveAsync(AuthIdentity identity, CancellationToken ct)
    {
        var snapshot = await identityStore.ReadCurrentAsync(identity.UserId, ct);
        if (!snapshot.IsActive) return false;
        if (!snapshot.Ready || snapshot.UserId != identity.UserId || snapshot.Version != identity.Version || snapshot.SessionGeneration != identity.SessionGeneration) throw new SecurityUnavailableException();
        return identity.IsActive && identity.Ready;
    }

    private void AddOutbox(SessionState state, DateTimeOffset now)
    {
        var payload = JsonSerializer.Serialize(state);
        db.OutboxMessages.Add(new AuthOutboxMessage { OperationId = state.OperationId, UserId = state.UserId, Kind = "SessionStateChanged",
            Payload = payload, PayloadHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant(),
            Version = state.Version, CreatedAt = now });
    }
    private static RefreshCredential Credential(AuthSession session, string token, DateTimeOffset now) =>
        new() { Id = Guid.NewGuid(), SessionId = session.SessionId, TokenHash = Hash(token), CreatedAt = now, ExpiresAt = session.AbsoluteExpiresAt };
    private static string Generate() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static string Hash(string token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length != 43 || token.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_'))
            throw new InvalidRefreshTokenException();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();
    }
}
