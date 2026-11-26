using System.Globalization;
using System.Text.Json;
using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Models;
namespace CloudDms.Auth.Infrastructure.Security;
public sealed class RedisIdentityStateStore(ISecurityRedis redis) : IAuthIdentityStateStore
{
    public async Task<AuthIdentityState> ReadCurrentAsync(Guid userId, CancellationToken ct)
    {
        var raw = await redis.ExecuteAsync("identity-read", ["auth:identity:" + userId.ToString("N")], [userId.ToString("N"), userId.ToString()], ct);
        try
        {
            using var document = JsonDocument.Parse(raw); var value = document.RootElement;
            if (!value.TryGetProperty("userId", out var id) || (id.GetString() != userId.ToString("N") && id.GetString() != userId.ToString())) throw new SecurityUnavailableException();
            var generation = value.TryGetProperty("sessionGeneration", out var counter) ? counter.GetInt64() : 0;
            if (generation < 0) throw new SecurityUnavailableException();
            return new(userId, value.GetProperty("active").GetBoolean(), value.GetProperty("ready").GetBoolean(), value.GetProperty("identityVersion").GetInt64()) { SessionGeneration = generation };
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException) { throw new SecurityUnavailableException(); }
    }
    public async Task<string> BlockAsync(Guid userId, Guid operationId, long expectedVersion, Guid? expectedPendingOperation, CancellationToken ct)
    {
        var result = await redis.ExecuteAsync("identity-block", ["auth:identity:" + userId.ToString("N")],
            [userId.ToString("N"), operationId.ToString("N"), expectedVersion.ToString(CultureInfo.InvariantCulture), expectedPendingOperation?.ToString("N") ?? ""], ct);
        using var document = JsonDocument.Parse(result);
        if (!document.RootElement.TryGetProperty("generation", out var value) || value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
            throw new SecurityUnavailableException();
        return value.GetString()!;
    }
}
