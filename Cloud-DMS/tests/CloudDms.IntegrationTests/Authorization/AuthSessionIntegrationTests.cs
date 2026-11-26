using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Security;
using CloudDms.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CloudDms.IntegrationTests.Authorization;

[CollectionDefinition("Auth sessions", DisableParallelization = true)]
public sealed class AuthSessionsCollection : ICollectionFixture<MySqlFixture>, ICollectionFixture<RedisFixture> { }

[Collection("Auth sessions")]
public sealed class AuthSessionIntegrationTests(MySqlFixture mysql, RedisFixture redis)
{
    [Fact]
    public async Task PendingDatabaseScopeReconstructsBarrierAndOutboxCanFinish()
    {
        await using var db = mysql.CreateDbContext();
        var tenant = new Tenant(Guid.NewGuid(), "Pending session test", Guid.NewGuid().ToString("N"), 1000);
        db.Tenants.Add(tenant); await db.SaveChangesAsync();
        // Initial rebuild to get Redis into ready state.
        await redis.RebuildAsync(db);
        using var client = redis.CreateClient();
        var readiness = new RedisReadiness(client);
        var scope = $"tenant:{tenant.Id:N}";
        var coordinator = new AuthorizationMutationCoordinator(db, client, readiness, NullLogger<AuthorizationMutationCoordinator>.Instance);
        var receipt = await coordinator.ExecuteAsync(new MutationRequest(scope, Guid.NewGuid().ToString("N"), new string('a', 64)), MySqlFixture.LegacyUserId, _ => Task.CompletedTask, CancellationToken.None);
        await redis.RestartAsync();
        // Rebuild again after restart - should restore the pending scope barrier.
        await using var db2 = mysql.CreateDbContext();
        await redis.RebuildAsync(db2);
        var marker = await redis.GetStringAsync($"dms:scope:{scope}");
        Assert.Contains(receipt.OperationId.ToString("N"), marker);
        Assert.Contains("\"updating\":true", marker);
        using var restoredClient = redis.CreateClient();
        var restoredReadiness = new RedisReadiness(restoredClient);
        await new AuthorizationProjectionWriter(db, restoredClient).PublishAsync(receipt.OperationId, CancellationToken.None);
        Assert.Equal(AuthorizationOperationStatus.Applied, (await db.AuthorizationOperations.SingleAsync(x => x.Id == receipt.OperationId)).Status);
        Assert.Contains("\"updating\":false", await redis.GetStringAsync($"dms:scope:{scope}"));
    }

    [Fact]
    public async Task RebuildDetectsOrphanedUpdatingMarkerWithUnknownOperation()
    {
        using var client = redis.CreateClient();
        await using var db = mysql.CreateDbContext();
        var key = $"dms:scope:tenant:{Guid.NewGuid():N}";
        // Write an updating marker with an operationId that has no matching DB record.
        await redis.SetStringAsync(key, "{\"schemaVersion\":1,\"version\":1,\"updating\":true,\"complete\":true,\"operationId\":\"" + Guid.NewGuid().ToString("N") + "\"}");
        try
        {
            await Assert.ThrowsAsync<SecurityUnavailableException>(() => redis.RebuildAsync(db));
            Assert.NotNull(await redis.GetStringAsync(key));
        }
        finally { await redis.SetStringAsync(key, "{\"schemaVersion\":1,\"version\":0,\"updating\":false,\"complete\":true}"); }
    }
}
