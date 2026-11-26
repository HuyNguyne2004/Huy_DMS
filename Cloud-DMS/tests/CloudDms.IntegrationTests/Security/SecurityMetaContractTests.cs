using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Infrastructure.Security;
using CloudDms.IntegrationTests.Support;
using StackExchange.Redis;
using Xunit;

using DmsRedisReadiness = CleanArchCqrs.Infrastructure.Security.RedisReadiness;

namespace CloudDms.IntegrationTests.Security;

[Collection("Redis security readiness")]
public sealed class SecurityMetaContractTests(RedisFixture fixture)
{
    [Fact]
    public async Task DmsReadiness_ReadsMetaWrittenAsJsonString()
    {
        using var client = fixture.CreateClient();
        var runId = await new DmsRedisReadiness(client).GetCurrentServerRunIdAsync(CancellationToken.None);

        await fixture.SetStringAsync(
            "security:meta",
            $"{{\"generation\":\"g1\",\"state\":\"ready\",\"serverRunId\":\"{runId}\",\"schemaVersion\":1}}");

        var readiness = new DmsRedisReadiness(client);
        var generation = await readiness.AssertReadyAsync(CancellationToken.None);

        Assert.Equal("g1", generation);
    }

    [Fact]
    public async Task DmsSetReadiness_WritesMetaAsJsonString()
    {
        using var client = fixture.CreateClient();
        var runId = await new DmsRedisReadiness(client).GetCurrentServerRunIdAsync(CancellationToken.None);
        var readiness = new DmsRedisReadiness(client);

        await readiness.SetReadyAsync("g1", runId, CancellationToken.None);

        var raw = await fixture.GetStringAsync("security:meta");
        Assert.NotNull(raw);
        Assert.Contains("\"generation\"", raw);
        Assert.Contains("g1", raw);
        Assert.Contains("\"state\"", raw);
        Assert.Contains("\"ready\"", raw);
        // Must be a JSON string, not a HASH — verify it starts with '{'
        Assert.StartsWith("{", raw.TrimStart());
    }

    [Fact]
    public async Task AuthGet_DoesNotThrowWrongType_OnDmsWrittenJsonMeta()
    {
        // Step 1: DMS writes security:meta as a JSON string.
        using var dmsClient = fixture.CreateClient();
        var runId = await new DmsRedisReadiness(dmsClient).GetCurrentServerRunIdAsync(CancellationToken.None);
        await new DmsRedisReadiness(dmsClient).SetReadyAsync("g1", runId, CancellationToken.None);

        // Step 2: Auth reads the key with a plain GET (StringGetAsync) — the same command
        // AssertReadyAsync uses internally.  Before this fix, DMS wrote a HASH and GET
        // threw WRONGTYPE.  Now DMS writes a STRING, so GET succeeds.
        using var multiplexer = await ConnectionMultiplexer.ConnectAsync(fixture.ConnectionString);
        var db = multiplexer.GetDatabase();
        var raw = (string?)await db.StringGetAsync("security:meta");

        // Step 3: assert wire-level contract.
        Assert.False(string.IsNullOrEmpty(raw), "security:meta must exist as a non-empty value");
        Assert.StartsWith("{", raw!.TrimStart(), StringComparison.Ordinal);
        Assert.Contains("\"generation\"", raw, StringComparison.Ordinal);
        Assert.Contains("\"g1\"", raw, StringComparison.Ordinal);

        // Step 4: key type must be String, not Hash (the WRONGTYPE root cause).
        var keyType = await db.KeyTypeAsync("security:meta");
        Assert.Equal(RedisType.String, keyType);
    }

    [Fact]
    public async Task DmsScripts_TreatHashMetaAsUnavailable()
    {
        using var multiplexer = await ConnectionMultiplexer.ConnectAsync(fixture.ConnectionString);
        var db = multiplexer.GetDatabase();

        // Write security:meta as a HASH (old format) to simulate WRONGTYPE scenario
        await db.KeyDeleteAsync("security:meta");
        await db.HashSetAsync("security:meta", new HashEntry[] { new("state", "ready") });

        var userId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();

        using var client = fixture.CreateClient();
        var store = new RedisAccessSnapshotStore(client, new DmsRedisReadiness(client));

        var actor = new CleanArchCqrs.Application.Common.Authorization.ActorIdentity(userId, sessionId);
        var target = new CleanArchCqrs.Application.Common.Authorization.AuthorizationTarget("none", null);

        // evaluate-access must not throw WRONGTYPE; instead it should return securityReady=false,
        // which RedisAccessSnapshotStore maps to SecurityUnavailableException (not WRONGTYPE).
        await Assert.ThrowsAsync<SecurityUnavailableException>(
            () => store.ReadAsync(actor, target, CancellationToken.None));
    }

}
