using System.Text.Json;
using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Infrastructure.Security;
using CloudDms.IntegrationTests.Support;

namespace CloudDms.IntegrationTests.Security;

[Collection("Redis security readiness")]
public sealed class AuthSessionSnapshotTests(RedisFixture fixture)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task ActiveSession_IsAuthenticated()
    {
        using var ctx = await BuildAsync();
        var input = await ctx.Store.ReadAsync(ctx.Actor, new("none", null), CancellationToken.None);
        var result = ctx.Evaluator.Evaluate(input, "context.validate");
        Assert.NotEqual(AuthorizationDecision.Unauthenticated, result.Decision);
        Assert.NotEqual(AuthorizationDecision.Unavailable, result.Decision);
    }

    [Fact]
    public async Task BlockedSession_IsUnauthenticated()
    {
        using var ctx = await BuildAsync(blocked: true);
        var input = await ctx.Store.ReadAsync(ctx.Actor, new("none", null), CancellationToken.None);
        var result = ctx.Evaluator.Evaluate(input, "context.validate");
        Assert.Equal(AuthorizationDecision.Unauthenticated, result.Decision);
    }

    [Fact]
    public async Task SessionGenerationBehindIdentity_IsUnauthenticated()
    {
        using var ctx = await BuildAsync(sessionGeneration: 1, identitySessionGeneration: 2);
        var input = await ctx.Store.ReadAsync(ctx.Actor, new("none", null), CancellationToken.None);
        var result = ctx.Evaluator.Evaluate(input, "context.validate");
        Assert.Equal(AuthorizationDecision.Unauthenticated, result.Decision);
    }

    [Fact]
    public async Task AbsoluteExpiryPassed_IsUnauthenticated()
    {
        using var ctx = await BuildAsync(absoluteExpiresAt: DateTimeOffset.UtcNow.AddHours(-1));
        var input = await ctx.Store.ReadAsync(ctx.Actor, new("none", null), CancellationToken.None);
        var result = ctx.Evaluator.Evaluate(input, "context.validate");
        Assert.Equal(AuthorizationDecision.Unauthenticated, result.Decision);
    }

    [Fact]
    public async Task IdentityNotReady_IsUnavailable()
    {
        using var ctx = await BuildAsync(identityReady: false);
        var input = await ctx.Store.ReadAsync(ctx.Actor, new("none", null), CancellationToken.None);
        var result = ctx.Evaluator.Evaluate(input, "context.validate");
        Assert.Equal(AuthorizationDecision.Unavailable, result.Decision);
    }

    [Fact]
    public async Task MissingSessionKey_IsUnavailable()
    {
        using var ctx = await BuildAsync(seedSession: false);
        var input = await ctx.Store.ReadAsync(ctx.Actor, new("none", null), CancellationToken.None);
        var result = ctx.Evaluator.Evaluate(input, "context.validate");
        Assert.Equal(AuthorizationDecision.Unavailable, result.Decision);
    }

    private async Task<TestContext> BuildAsync(
        bool blocked = false,
        long sessionGeneration = 1,
        long identitySessionGeneration = 1,
        DateTimeOffset? absoluteExpiresAt = null,
        bool identityReady = true,
        bool seedSession = true)
    {
        var userId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var generation = Guid.NewGuid().ToString("N");
        var actor = new ActorIdentity(userId, sessionId);

        var client = fixture.CreateClient();
        var readiness = new RedisReadiness(client);
        var runId = await readiness.GetCurrentServerRunIdAsync(CancellationToken.None);
        await readiness.SetReadyAsync(generation, runId, CancellationToken.None);

        // dms:user
        var user = new
        {
            userId,
            tenantId,
            departmentId = (Guid?)null,
            isActive = true,
            version = 1L,
            roles = new[] { "Employee" },
            permissions = new[] { "file.read" },
            complete = true
        };
        await fixture.SetStringAsync($"dms:user:{userId:N}", JsonSerializer.Serialize(user, JsonOptions));

        // auth:session
        if (seedSession)
        {
            var session = new
            {
                schemaVersion = 1,
                complete = true,
                userId,
                active = true,
                blocked,
                absoluteExpiresAt = (absoluteExpiresAt ?? DateTimeOffset.UtcNow.AddHours(1)).ToString("O"),
                version = 1L,
                sessionGeneration
            };
            await fixture.SetStringAsync($"auth:session:{sessionId:N}", JsonSerializer.Serialize(session, JsonOptions));
        }

        // auth:identity
        var identity = new
        {
            schemaVersion = 1,
            active = true,
            ready = identityReady,
            identityVersion = 1L,
            sessionGeneration = identitySessionGeneration
        };
        await fixture.SetStringAsync($"auth:identity:{userId:N}", JsonSerializer.Serialize(identity, JsonOptions));

        // dms scopes
        var scope = JsonSerializer.Serialize(new { version = 1L, updating = false, complete = true }, JsonOptions);
        await fixture.SetStringAsync("dms:scope:global", scope);
        await fixture.SetStringAsync($"dms:scope:tenant:{tenantId:N}", scope);

        var store = new RedisAccessSnapshotStore(client, readiness);
        var evaluator = new AccessPolicyEvaluator();
        return new TestContext(client, actor, store, evaluator);
    }

    private sealed record TestContext(
        RedisSecurityClient Client,
        ActorIdentity Actor,
        RedisAccessSnapshotStore Store,
        AccessPolicyEvaluator Evaluator) : IDisposable
    {
        public void Dispose() => Client.Dispose();
    }
}
