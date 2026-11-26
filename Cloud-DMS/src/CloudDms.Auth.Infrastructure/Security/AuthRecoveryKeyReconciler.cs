using System.Data;
using System.Text.Json;
using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Models;
using CloudDms.Auth.Domain.Entities;
using CloudDms.Auth.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CloudDms.Auth.Infrastructure.Security;

internal sealed class AuthRecoveryKeyReconciler(AuthDbContext db, RedisSecurityClient redis, AuthRecoveryBatchLimiter limiter)
{
    internal static bool IsOwnedKey(string key)
    {
        var prefix = key.StartsWith("auth:identity:", StringComparison.Ordinal) ? "auth:identity:" : key.StartsWith("auth:session:", StringComparison.Ordinal) ? "auth:session:" : null;
        return prefix is not null && key.Length == prefix.Length + 32 && Guid.TryParseExact(key[prefix.Length..], "N", out var id)
            && key[prefix.Length..] == id.ToString("N");
    }

    internal async Task<List<string>> KeysAsync(AuthRecoveryRuntime runtime, CancellationToken ct)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal); var cursor = "0";
        do
        {
            await limiter.WaitAsync(ct); var page = await redis.ScanOwnedKeysAsync(runtime, cursor, ct); limiter.Complete();
            cursor = page.Cursor; foreach (var key in page.Keys.Where(IsOwnedKey)) keys.Add(key);
        } while (cursor != "0");
        return keys.Order(StringComparer.Ordinal).ToList();
    }

    // All guarded writers finished before our X-lock; committed fence rejects new writers even
    // if its connection dies. DB absence here proves a create did not commit, never an active outcome.
    internal async Task ReconcileMarkersAsync(AuthRecoveryRuntime runtime, string generation, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var keys in (await KeysAsync(runtime, ct)).Chunk(32))
        {
            await limiter.WaitAsync(ct);
            var raw = await redis.ExecuteRecoveryAsync(runtime, "auth-recovery-read-batch", keys, [], ct); limiter.Complete();
            var values = JsonSerializer.Deserialize<string?[]>(raw) ?? throw new SecurityUnavailableException();
            for (var index = 0; index < keys.Length; index++)
            {
                if (values[index] is null) continue;
                JsonDocument document;
                try { document = JsonDocument.Parse(values[index]!); }
                catch (JsonException)
                {
                    var isIdentity = keys[index].StartsWith("auth:identity:", StringComparison.Ordinal);
                    var entityId = Guid.ParseExact(keys[index][(isIdentity ? "auth:identity:".Length : "auth:session:".Length)..], "N");
                    await limiter.WaitAsync(ct);
                    var exists = isIdentity ? await db.Identities.AnyAsync(x => x.UserId == entityId, ct) : await db.Sessions.AnyAsync(x => x.SessionId == entityId, ct);
                    limiter.Complete();
                    if (exists) throw new SecurityUnavailableException();
                    continue; // authoritative absence under the same freeze; no active reconstruction
                }
                using var parsed = document; var marker = document.RootElement;
                if (!marker.TryGetProperty("blocked", out var blocked) || !blocked.GetBoolean()) continue;
                var identityMarker = keys[index].StartsWith("auth:identity:", StringComparison.Ordinal);
                if (!marker.TryGetProperty("operationId", out var operation) || !Guid.TryParseExact(operation.GetString(), "N", out var id)
                    || !marker.TryGetProperty(identityMarker ? "identityVersion" : "version", out var version) || !version.TryGetInt64(out var number) || number < 0) throw new SecurityUnavailableException();
                await limiter.WaitAsync(ct);
                var ledger = await db.OutboxMessages.AsNoTracking().SingleOrDefaultAsync(x => x.OperationId == id, ct); limiter.Complete();
                var sid = Guid.ParseExact(keys[index][(identityMarker ? "auth:identity:".Length : "auth:session:".Length)..], "N");
                if (identityMarker)
                {
                    await limiter.WaitAsync(ct); var identity = await db.Identities.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == sid, ct); limiter.Complete();
                    if (ledger is null && identity is not null) throw new SecurityUnavailableException(); // DMS must reconcile unknown identity authority
                    if (ledger is not null && (ledger.Kind != "IdentityProvisioned" || ledger.UserId != sid || identity is null || ledger.Version > identity.Version || number > ledger.Version))
                        throw new SecurityUnavailableException();
                    continue;
                }
                if (ledger is not null)
                {
                    if (ledger.Kind != "SessionStateChanged" || AuthRecoveryProjectionBuilder.Hash(ledger.Payload) != ledger.PayloadHash) throw new SecurityUnavailableException();
                    var state = JsonSerializer.Deserialize<SessionState>(ledger.Payload) ?? throw new SecurityUnavailableException();
                    if (state.SessionId != sid || state.OperationId != id || state.Version != ledger.Version || number > state.Version) throw new SecurityUnavailableException();
                    continue; // builder proves exact durable state/version/pending outcome before publication
                }
                await limiter.WaitAsync(ct);
                await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                var session = await db.Sessions.FromSqlInterpolated($"SELECT * FROM Sessions WHERE SessionId={sid} FOR UPDATE").SingleOrDefaultAsync(ct);
                if (session is not null)
                {
                    if (number > session.Version || session.PendingOperationId is not null) throw new SecurityUnavailableException();
                    session.IsActive = false; session.Version++; var revoke = Guid.NewGuid(); session.PendingOperationId = revoke;
                    var state = new SessionState(session.UserId, sid, false, session.AbsoluteExpiresAt, session.Version) { OperationId = revoke, Generation = generation, SessionGeneration = session.SessionGeneration };
                    var payload = JsonSerializer.Serialize(state);
                    db.OutboxMessages.Add(new AuthOutboxMessage { OperationId = revoke, UserId = session.UserId, Kind = "SessionStateChanged", Version = session.Version,
                        Payload = payload, PayloadHash = AuthRecoveryProjectionBuilder.Hash(payload), CreatedAt = now });
                    await db.SaveChangesAsync(ct);
                }
                await transaction.CommitAsync(ct); db.ChangeTracker.Clear(); limiter.Complete();
            }
        }
    }

    internal async Task ReconcileLedgerAsync(AuthRecoveryProjectionBuilder builder, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var batch in builder.Ledger.Values.Where(x => x.PublishedAt is null).Chunk(500))
        {
            await limiter.WaitAsync(ct); await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            foreach (var message in batch)
            {
                db.Attach(message); message.ProjectionAppliedAt ??= now; message.PublishedAt = now;
                if (message.Kind == "SessionStateChanged")
                {
                    var state = JsonSerializer.Deserialize<SessionState>(message.Payload)!; var session = builder.Sessions[state.SessionId];
                    if (session.PendingOperationId != message.OperationId) throw new SecurityUnavailableException();
                    db.Attach(session); session.PendingOperationId = null;
                }
                else if (builder.Identities[message.UserId] is var identity && identity.PendingOperationId == message.OperationId)
                { db.Attach(identity); identity.PendingOperationId = null; }
            }
            await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct); db.ChangeTracker.Clear(); limiter.Complete();
        }
    }
}
