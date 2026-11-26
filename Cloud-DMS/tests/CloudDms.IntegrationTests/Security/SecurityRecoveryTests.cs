using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Infrastructure.Security;
using CleanArchCqrs.Infrastructure.Workers;
using CloudDms.IntegrationTests.Support;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CloudDms.IntegrationTests.Security;

[CollectionDefinition("Security recovery", DisableParallelization = true)]
public sealed class SecurityRecoveryCollection : ICollectionFixture<MySqlFixture>, ICollectionFixture<RedisFixture> { }

[Collection("Security recovery")]
public sealed class SecurityRecoveryTests(MySqlFixture mysql, RedisFixture redis)
{
    // -------------------------------------------------------------------------
    // Test 1: When meta is already "ready", worker must NOT change generation.
    // -------------------------------------------------------------------------
    [Fact(Skip = "Requires Docker")]
    public async Task Startup_WithReadyMeta_DoesNotChangeGeneration()
    {
        await using var db = mysql.CreateDbContext();
        // Perform a full rebuild to get a known generation into Redis.
        var generation1 = await redis.RebuildAsync(db);
        using var client = redis.CreateClient();
        var readiness = new RedisReadiness(client);
        // Confirm meta is ready with generation1.
        var current = await readiness.AssertReadyAsync(CancellationToken.None);
        Assert.Equal(generation1, current);

        // Run the recovery worker one cycle; meta is already "ready", so no rebuild should occur.
        var participant = new TestAuthRecoveryParticipant(redis.ConnectionString);
        var rebuilder = new SecurityRebuilder(db, client, participant);
        var worker = new SecurityRecoveryWorker(
            new SingletonScopeFactory(db, client, participant), readiness,
            NullLogger<SecurityRecoveryWorker>.Instance);
        await worker.RecoverIfClosedAsync(CancellationToken.None);

        // Generation must not change.
        var after = await readiness.AssertReadyAsync(CancellationToken.None);
        Assert.Equal(generation1, after);
        // No rebuild was triggered, so participant should not have been called.
        Assert.Empty(participant.PreparedRequests);
    }

    // -------------------------------------------------------------------------
    // Test 2: When meta is "closed", worker rebuilds and Auth lease is acquired.
    // -------------------------------------------------------------------------
    [Fact(Skip = "Requires Docker")]
    public async Task ClosedMeta_WorkerRebuildsWithAuthLease()
    {
        await using var db = mysql.CreateDbContext();
        var tenant = new Tenant(Guid.NewGuid(), "Recovery test", Guid.NewGuid().ToString("N"), 1000);
        var user = new User(tenant.Id, null, $"recovery-{Guid.NewGuid():N}@example.test", "A", "B", null);
        db.Tenants.Add(tenant); db.Users.Add(user); await db.SaveChangesAsync();

        // Write a "closed" meta so the worker triggers a rebuild.
        var closedGeneration = Guid.NewGuid().ToString("N");
        var runId = Guid.NewGuid().ToString("N");
        await redis.SetStringAsync("security:meta",
            $"{{\"schemaVersion\":1,\"generation\":\"{closedGeneration}\",\"state\":\"closed\",\"serverRunId\":\"{runId}\"}}");

        using var client = redis.CreateClient();
        var readiness = new RedisReadiness(client);
        var participant = new TestAuthRecoveryParticipant(redis.ConnectionString);
        var worker = new SecurityRecoveryWorker(
            new SingletonScopeFactory(db, client, participant), readiness,
            NullLogger<SecurityRecoveryWorker>.Instance);

        await worker.RecoverIfClosedAsync(CancellationToken.None);

        // Auth PrepareAsync must have been called exactly once.
        Assert.Single(participant.PreparedRequests);
        // Meta must be "ready" after rebuild.
        var newGeneration = await readiness.AssertReadyAsync(CancellationToken.None);
        Assert.NotNull(newGeneration);
        // dms:user:* keys for the user must exist.
        var userKey = await redis.GetStringAsync($"dms:user:{user.Id:N}");
        Assert.NotNull(userKey);
    }

    // -------------------------------------------------------------------------
    // Test 3: While meta is "closed", read and evaluate return Unavailable.
    // -------------------------------------------------------------------------
    [Fact(Skip = "Requires Docker")]
    public async Task DuringRecovery_RequestsAreUnavailable()
    {
        // Write a "closed" meta to simulate mid-recovery state.
        var closedGeneration = Guid.NewGuid().ToString("N");
        var runId = Guid.NewGuid().ToString("N");
        await redis.SetStringAsync("security:meta",
            $"{{\"schemaVersion\":1,\"generation\":\"{closedGeneration}\",\"state\":\"closed\",\"serverRunId\":\"{runId}\"}}");

        using var client = redis.CreateClient();
        var readiness = new RedisReadiness(client);
        // AssertReadyAsync must throw while meta is "closed".
        await Assert.ThrowsAsync<SecurityUnavailableException>(() => readiness.AssertReadyAsync(CancellationToken.None));
        // ReadAsync (which calls AssertReadyAsync internally) must also throw.
        var snapshots = new RedisAccessSnapshotStore(client, readiness);
        var actor = new ActorIdentity(Guid.NewGuid(), Guid.NewGuid());
        var target = new AuthorizationTarget("", null);
        await Assert.ThrowsAsync<SecurityUnavailableException>(() => snapshots.ReadAsync(actor, target, CancellationToken.None));
    }

    // -------------------------------------------------------------------------
    // Test 4 (Review Focus 2): After recovery, a session written with the new
    // generation can be evaluated — not Unavailable / Unauthenticated.
    // -------------------------------------------------------------------------
    [Fact(Skip = "Requires Docker")]
    public async Task SessionSurvivesRecovery()
    {
        await using var db = mysql.CreateDbContext();
        var tenant = new Tenant(Guid.NewGuid(), "Session survival", Guid.NewGuid().ToString("N"), 1000);
        var user = new User(tenant.Id, null, $"survivor-{Guid.NewGuid():N}@example.test", "A", "B", null);
        db.Tenants.Add(tenant); db.Users.Add(user); await db.SaveChangesAsync();

        // Write a "closed" meta.
        var closedGeneration = Guid.NewGuid().ToString("N");
        var runId = Guid.NewGuid().ToString("N");
        await redis.SetStringAsync("security:meta",
            $"{{\"schemaVersion\":1,\"generation\":\"{closedGeneration}\",\"state\":\"closed\",\"serverRunId\":\"{runId}\"}}");

        using var client = redis.CreateClient();
        var readiness = new RedisReadiness(client);
        var participant = new TestAuthRecoveryParticipant(redis.ConnectionString);
        var worker = new SecurityRecoveryWorker(
            new SingletonScopeFactory(db, client, participant), readiness,
            NullLogger<SecurityRecoveryWorker>.Instance);

        // Run one recovery cycle.
        await worker.RecoverIfClosedAsync(CancellationToken.None);

        // After recovery, the new generation must be accessible and different from the stale closed one.
        var newGeneration = await readiness.AssertReadyAsync(CancellationToken.None);
        Assert.NotNull(newGeneration);
        Assert.NotEqual(closedGeneration, newGeneration);
        Assert.Single(participant.PreparedRequests);
        Assert.Equal(newGeneration, participant.PreparedRequests[0].Generation);

        // Write auth:session and auth:identity keys to simulate Auth having acknowledged the new generation.
        // These are written by Auth (via TestAuthLease.ApproveAsync), but session tokens for specific users
        // must be written separately (simulating Auth's session store for the new generation).
        var sessionId = Guid.NewGuid();
        var absoluteExpiry = DateTimeOffset.UtcNow.AddHours(1).ToString("o");
        await redis.SetStringAsync($"auth:session:{sessionId:N}",
            $"{{\"userId\":\"{user.Id:N}\",\"active\":true,\"blocked\":false,\"absoluteExpiresAt\":\"{absoluteExpiry}\",\"version\":0,\"complete\":true,\"sessionGeneration\":1}}");
        await redis.SetStringAsync($"auth:identity:{user.Id:N}",
            $"{{\"active\":true,\"ready\":true,\"identityVersion\":0,\"sessionGeneration\":1}}");

        // Load the access snapshot for this user+session.
        var snapshots = new RedisAccessSnapshotStore(client, readiness);
        var actor = new ActorIdentity(user.Id, sessionId);
        var target = new AuthorizationTarget("", null);
        var input = await snapshots.ReadAsync(actor, target, CancellationToken.None);

        // Evaluate any action — result must be Allow or Deny, not Unavailable or Unauthenticated.
        var evaluator = new AccessPolicyEvaluator();
        var result = evaluator.Evaluate(input, "file.read");
        Assert.NotEqual(AuthorizationDecision.Unavailable, result.Decision);
        Assert.NotEqual(AuthorizationDecision.Unauthenticated, result.Decision);
    }

    // ---------------------------------------------------------------------------
    // Helper: minimal IServiceScopeFactory that always provides SecurityRebuilder.
    // ---------------------------------------------------------------------------
    private sealed class SingletonScopeFactory : IServiceScopeFactory
    {
        private readonly IServiceProvider _provider;

        public SingletonScopeFactory(
            CleanArchCqrs.Infrastructure.Persistence.AppDbContext db,
            RedisSecurityClient client,
            TestAuthRecoveryParticipant participant)
        {
            _provider = new SingletonServiceProvider(db, client, participant);
        }

        public IServiceScope CreateScope() => new SingletonScope(_provider);

        private sealed class SingletonScope(IServiceProvider provider) : IServiceScope
        {
            public IServiceProvider ServiceProvider => provider;
            public void Dispose() { }
        }

        private sealed class SingletonServiceProvider(
            CleanArchCqrs.Infrastructure.Persistence.AppDbContext db,
            RedisSecurityClient client,
            TestAuthRecoveryParticipant participant) : IServiceProvider
        {
            public object? GetService(Type serviceType)
            {
                if (serviceType == typeof(ISecurityRecoveryCoordinator))
                    return new SecurityRebuilder(db, client, participant);
                return null;
            }
        }
    }
}
