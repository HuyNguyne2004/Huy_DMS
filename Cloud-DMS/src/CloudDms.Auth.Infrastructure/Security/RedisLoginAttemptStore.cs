using System.Text.Json;
using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Models;
namespace CloudDms.Auth.Infrastructure.Security;
public sealed class RedisLoginAttemptStore(ISecurityRedis redis) : ILoginAttemptStore
{
    public Task<LoginAttemptState> GetAsync(string emailKey, CancellationToken ct) => ExecuteAsync(emailKey, "get", ct);
    public Task<LoginAttemptState> CompleteAsync(string emailKey, bool passwordValid, CancellationToken ct) => ExecuteAsync(emailKey, passwordValid ? "success" : "failure", ct);
    private async Task<LoginAttemptState> ExecuteAsync(string emailKey, string mode, CancellationToken ct)
    {
        if (emailKey.Length != 64 || emailKey.Any(c => c is not (>= '0' and <= '9') and not (>= 'a' and <= 'f'))) throw new ArgumentException("Invalid login key.");
        var raw = await redis.ExecuteAsync("complete-login", ["auth:login:" + emailKey], [mode], ct);
        try
        {
            using var document = JsonDocument.Parse(raw); var value = document.RootElement;
            var allowed = value.GetProperty("allowed").GetBoolean(); var count = value.GetProperty("failures").GetInt32();
            var locked = value.GetProperty("lockedUntil"); var retry = value.GetProperty("retryAfterSeconds").GetInt32();
            var until = locked.ValueKind == JsonValueKind.Null ? (DateTimeOffset?)null : DateTimeOffset.FromUnixTimeMilliseconds(locked.GetInt64());
            if (count is < 0 or > 5 || allowed != (until is null) || retry < 0 || (!allowed && (count != 5 || retry == 0))) throw new SecurityUnavailableException();
            return new(allowed, count, until) { RetryAfterSeconds = retry };
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or ArgumentOutOfRangeException or FormatException) { throw new SecurityUnavailableException(); }
    }
}
