using System.Data;
using System.Text.Json;
using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Domain.Entities;
using CloudDms.Auth.Infrastructure.Persistence;
using CloudDms.Auth.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace CloudDms.Auth.Infrastructure.Services;

internal static class AuthIdentityOutboxPublisher
{
    // Caller holds shared freeze guard + identity advisory lock through all ACK phases.
    internal static async Task<int> PublishHeldAsync(AuthDbContext db, ISecurityRedis redis, AuthIdentity identity, DateTimeOffset now, CancellationToken ct)
    {
        var key = "auth:identity:" + identity.UserId.ToString("N");
        if (identity.PendingOperationId is not { } pending)
        {
            if (await redis.ExecuteAsync("identity-verify-current", [key], [AuthRecoveryProjectionBuilder.Identity(identity)], ct) != "verified") throw new SecurityUnavailableException();
            return await FinalizeAsync(db, identity, now, ct);
        }
        var operation = await db.OutboxMessages.AsNoTracking().SingleAsync(x => x.OperationId == pending, ct);
        using var document = JsonDocument.Parse(operation.Payload); var payload = document.RootElement;
        if (operation.Kind != "IdentityProvisioned" || operation.UserId != identity.UserId || operation.Version != identity.Version
            || payload.GetProperty("operationId").GetString() != pending.ToString("N") || payload.GetProperty("identityVersion").GetInt64() != identity.Version
            || payload.GetProperty("active").GetBoolean() != identity.IsActive || payload.GetProperty("ready").GetBoolean() != identity.Ready
            || (payload.TryGetProperty("sessionGeneration", out var counter) ? counter.GetInt64() : 0) != identity.SessionGeneration)
            throw new SecurityUnavailableException();
        var generation = payload.GetProperty("generation").GetString()!;
        if (string.IsNullOrWhiteSpace(generation)) throw new SecurityUnavailableException();
        var confirmed = false;
        try
        {
            if (operation.ProjectionAppliedAt is not null && await redis.ExecuteAsync("identity-verify-current", [key], [AuthRecoveryProjectionBuilder.Identity(identity)], ct) == "verified")
                confirmed = true;
            else
            {
                if (await redis.ExecuteAsync("identity-project", [key], [pending.ToString("N"), Serialize(identity, true), generation], ct) != "published") throw new SecurityUnavailableException();
                db.ChangeTracker.Clear();
                await using (var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct))
                {
                    var ledger = await db.OutboxMessages.SingleAsync(x => x.OperationId == pending, ct); ledger.ProjectionAppliedAt ??= now;
                    await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct);
                }
                if (await redis.ExecuteAsync("identity-confirm", [key], [pending.ToString("N"), Serialize(identity, false), generation], ct) != "confirmed") throw new SecurityUnavailableException();
                confirmed = true;
            }
            return await FinalizeAsync(db, identity, now, ct);
        }
        catch
        {
            if (!confirmed && redis is ISecurityRedisMaintenance maintenance)
            {
                using var repair = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try { await maintenance.ExecuteAsync("identity-reblock", [key], [pending.ToString("N"), identity.Version.ToString(System.Globalization.CultureInfo.InvariantCulture), generation], repair.Token); } catch { }
            }
            throw;
        }
    }
    private static string Serialize(AuthIdentity identity, bool blocked) => JsonSerializer.Serialize(new
    {
        schemaVersion = 1, userId = identity.UserId.ToString("N"), active = identity.IsActive, ready = !blocked && identity.Ready,
        identityVersion = identity.Version, operationId = identity.PendingOperationId!.Value.ToString("N"), blocked, complete = true,
        sessionGeneration = identity.SessionGeneration
    });
    private static async Task<int> FinalizeAsync(AuthDbContext db, AuthIdentity expected, DateTimeOffset now, CancellationToken ct)
    {
        db.ChangeTracker.Clear(); await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var current = await db.Identities.FromSqlInterpolated($"SELECT * FROM Identities WHERE UserId={expected.UserId} FOR UPDATE").SingleAsync(ct);
        if (current.Version != expected.Version || current.PendingOperationId != expected.PendingOperationId) throw new SecurityUnavailableException();
        var messages = await db.OutboxMessages.Where(x => x.UserId == current.UserId && x.Kind == "IdentityProvisioned" && x.PublishedAt == null && x.Version <= current.Version).OrderBy(x => x.OperationId).Take(500).ToListAsync(ct);
        foreach (var message in messages) { message.ProjectionAppliedAt ??= now; message.PublishedAt = now; }
        if (current.PendingOperationId is { } pending)
        {
            var proof = await db.OutboxMessages.SingleAsync(x => x.OperationId == pending, ct);
            if (proof.ProjectionAppliedAt is null) throw new SecurityUnavailableException();
            proof.PublishedAt = now; current.PendingOperationId = null;
        }
        await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct); db.ChangeTracker.Clear(); return messages.Count;
    }
}
