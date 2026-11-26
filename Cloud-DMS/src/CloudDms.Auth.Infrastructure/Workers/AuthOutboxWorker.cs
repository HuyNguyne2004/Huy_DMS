using System.Security.Cryptography;
using System.Data;
using System.Text;
using System.Text.Json;
using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Models;
using CloudDms.Auth.Infrastructure.Persistence;
using CloudDms.Auth.Infrastructure.Security;
using CloudDms.Auth.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace CloudDms.Auth.Infrastructure.Workers;

public sealed class AuthOutboxWorker(IServiceScopeFactory scopes, TimeProvider time) : BackgroundService
{
    public static async Task<int> ProcessPendingIdentitiesAsync(AuthDbContext db, ISecurityRedis redis, TimeProvider time, CancellationToken ct)
    {
        await using var guard = await AuthMutationGuard.AcquireAsync(db, false, ct);
        db.ChangeTracker.Clear();
        var operations = await db.OutboxMessages.AsNoTracking().Where(x => x.Kind == "IdentityProvisioned" && x.PublishedAt == null)
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.OperationId).Take(32).ToListAsync(ct);
        var count = 0;
        foreach (var operation in operations)
        {
            await using var identityGuard = await AuthMutationGuard.AcquireAsync(db, false, ct);
            await identityGuard.LockIdentityAsync(operation.UserId, ct); db.ChangeTracker.Clear();
            if ((await db.OutboxMessages.AsNoTracking().SingleAsync(x => x.OperationId == operation.OperationId, ct)).PublishedAt is not null) continue;
            var identity = await db.Identities.AsNoTracking().SingleAsync(x => x.UserId == operation.UserId, ct);
            count += await AuthIdentityOutboxPublisher.PublishHeldAsync(db, redis, identity, time.GetUtcNow(), ct);
        }
        return count;
    }
    public static async Task<int> ProcessPendingSessionsAsync(AuthDbContext db, ISessionStateStore store, TimeProvider time, CancellationToken ct)
    {
        await using var guard = await AuthMutationGuard.AcquireAsync(db, false, ct);
        db.ChangeTracker.Clear();
        var operations = await db.OutboxMessages.AsNoTracking().Where(x => x.Kind == "SessionStateChanged" && x.PublishedAt == null)
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.OperationId).Take(32).ToListAsync(ct);
        var count = 0;
        foreach (var operation in operations)
        {
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(operation.Payload))).ToLowerInvariant();
            if (hash != operation.PayloadHash) throw new SecurityUnavailableException();
            SessionState state;
            try { state = JsonSerializer.Deserialize<SessionState>(operation.Payload) ?? throw new SecurityUnavailableException(); }
            catch (JsonException) { throw new SecurityUnavailableException(); }
            if (state.OperationId != operation.OperationId || state.UserId != operation.UserId || state.Version != operation.Version)
                throw new SecurityUnavailableException();
            // A new per-family guard holds the shared global fence through Redis + durable ACK.
            await using var family = await AuthMutationGuard.AcquireAsync(db, false, ct);
            await family.LockSessionAsync(state.SessionId, ct);
            db.ChangeTracker.Clear();
            var current = await db.Sessions.AsNoTracking().SingleAsync(x => x.SessionId == state.SessionId, ct);
            var ledger = await db.OutboxMessages.AsNoTracking().SingleAsync(x => x.OperationId == operation.OperationId, ct);
            if (ledger.PublishedAt is not null) continue;
            if (current.PendingOperationId != state.OperationId || (AuthSessionService.State(current, state.OperationId) with { Generation = state.Generation }) != state)
                throw new SecurityUnavailableException();
            await AuthSessionOutboxPublisher.PublishHeldAsync(db, store, state, time.GetUtcNow(), ct);
            count++;
        }
        return count;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                await ProcessPendingIdentitiesAsync(scope.ServiceProvider.GetRequiredService<AuthDbContext>(),
                    scope.ServiceProvider.GetRequiredService<ISecurityRedis>(), time, stoppingToken);
                await ProcessPendingSessionsAsync(scope.ServiceProvider.GetRequiredService<AuthDbContext>(),
                    scope.ServiceProvider.GetRequiredService<ISessionStateStore>(), time, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch { /* Ledger + marker remain pending; retry publication only, never replay the DB mutation. */ }
            await Task.Delay(TimeSpan.FromSeconds(1), time, stoppingToken);
        }
    }
}
