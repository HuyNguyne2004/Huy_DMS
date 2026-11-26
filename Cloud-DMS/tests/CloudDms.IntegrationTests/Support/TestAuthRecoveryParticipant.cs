using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CleanArchCqrs.Application.Common.Interfaces;
using StackExchange.Redis;

namespace CloudDms.IntegrationTests.Support;

/// <summary>
/// Stub IAuthSecurityRecoveryParticipant that records calls and writes auth:recovery:lease to Redis
/// so that recover-security.lua "open" mode succeeds.
/// </summary>
public sealed class TestAuthRecoveryParticipant(string redisConnectionString) : IAuthSecurityRecoveryParticipant
{
    private readonly List<SecurityRecoveryRequest> _calls = new();
    public IReadOnlyList<SecurityRecoveryRequest> PreparedRequests => _calls;

    public Task<IAuthSecurityRecoveryLease> PrepareAsync(SecurityRecoveryRequest request, CancellationToken ct)
    {
        _calls.Add(request);
        var leaseId = Guid.NewGuid().ToString("N");
        var authWatermark = Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes("auth:" + request.Generation))).ToLowerInvariant();
        var ack = new AuthSecurityRecoveryAcknowledgement(request.Generation, request.Runtime.ServerRunId, authWatermark)
        {
            LeaseId = leaseId,
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5)
        };
        return Task.FromResult<IAuthSecurityRecoveryLease>(
            new TestAuthLease(redisConnectionString, request, ack));
    }

    public Task<IAuthSecurityRecoveryLease> VerifyExistingAsync(SecurityRecoveryRequest request, string authWatermark, CancellationToken ct)
    {
        var leaseId = Guid.NewGuid().ToString("N");
        var ack = new AuthSecurityRecoveryAcknowledgement(request.Generation, request.Runtime.ServerRunId, authWatermark)
        {
            LeaseId = leaseId,
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5)
        };
        return Task.FromResult<IAuthSecurityRecoveryLease>(
            new TestAuthLease(redisConnectionString, request, ack));
    }
}

internal sealed class TestAuthLease(
    string connectionString,
    SecurityRecoveryRequest request,
    AuthSecurityRecoveryAcknowledgement ack) : IAuthSecurityRecoveryLease
{
    public AuthSecurityRecoveryAcknowledgement Acknowledgement => ack;

    public async Task ApproveAsync(CancellationToken ct)
    {
        // Write auth:recovery:lease so recover-security.lua "open" mode passes its lease check.
        using var multiplexer = await ConnectionMultiplexer.ConnectAsync(connectionString);
        var db = multiplexer.GetDatabase();
        var json = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            approved = true,
            generation = request.Generation,
            serverRunId = request.Runtime.ServerRunId,
            authWatermark = ack.DurableWatermark,
            dmsWatermark = request.DmsWatermark,
            leaseId = ack.LeaseId
        });
        await db.StringSetAsync("auth:recovery:lease", json, TimeSpan.FromMinutes(5));
    }

    public Task AbortAsync(CancellationToken ct) => Task.CompletedTask;
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
