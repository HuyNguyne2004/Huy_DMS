using System.Globalization;
using System.Text.Json;
using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Models;

namespace CloudDms.Auth.Infrastructure.Security;

public sealed class RedisSessionStateStore(ISecurityRedis redis, ISecurityRedisMaintenance? maintenance = null) : ISessionStateStore
{
    public async Task BlockAsync(Guid sessionId, Guid operationId, CancellationToken ct)
    {
        if (sessionId == Guid.Empty || operationId == Guid.Empty) throw new ArgumentException("Session operation is required.");
        await BlockCoreAsync(new SessionBlockContext(sessionId, operationId, Guid.Empty, -1), ct);
    }

    public Task<SessionBlockResult> BlockAsync(SessionBlockContext context, CancellationToken ct)
    {
        if (context.SessionId == Guid.Empty || context.OperationId == Guid.Empty || context.ExpectedUserId == Guid.Empty || context.ExpectedVersion < 0)
            throw new ArgumentException("Session mutation context is required.");
        return BlockCoreAsync(context, ct);
    }

    private async Task<SessionBlockResult> BlockCoreAsync(SessionBlockContext context, CancellationToken ct)
    {
        var result = await redis.ExecuteAsync("session-block", [Key(context.SessionId)],
            [context.OperationId.ToString("N"), context.ExpectedUserId.ToString("N"), context.ExpectedVersion.ToString(CultureInfo.InvariantCulture), context.SessionId.ToString("N")], ct);
        try
        {
            var block = JsonSerializer.Deserialize<SessionBlockResult>(result, new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new SecurityUnavailableException();
            if (string.IsNullOrWhiteSpace(block.Generation)) throw new SecurityUnavailableException();
            return block;
        }
        catch (JsonException) { throw new SecurityUnavailableException(); }
    }

    public async Task PublishAsync(SessionState state, CancellationToken ct)
    {
        if (state.OperationId == Guid.Empty || state.Version < 1 || string.IsNullOrWhiteSpace(state.Generation)) throw new ArgumentException("Session publication operation is required.");
        if (await redis.ExecuteAsync("session-publish", [Key(state.SessionId)],
            [state.OperationId.ToString("N"), state.Version.ToString(CultureInfo.InvariantCulture), Serialize(state, true), state.Generation], ct) != "published")
            throw new SecurityUnavailableException();
    }

    public async Task ConfirmAsync(SessionState state, CancellationToken ct)
    {
        if (await redis.ExecuteAsync("session-confirm", [Key(state.SessionId)],
            [state.OperationId.ToString("N"), state.Version.ToString(CultureInfo.InvariantCulture), Serialize(state), state.Generation], ct) != "confirmed")
            throw new SecurityUnavailableException();
    }

    public async Task ReblockAsync(SessionState state, CancellationToken ct)
    {
        var control = maintenance ?? redis as ISecurityRedisMaintenance ?? throw new SecurityUnavailableException();
        await control.ExecuteAsync("session-reblock", [Key(state.SessionId)],
            [state.OperationId.ToString("N"), state.Version.ToString(CultureInfo.InvariantCulture), state.Generation], ct);
    }

    internal static string Key(Guid sessionId) => "auth:session:" + sessionId.ToString("N");
    internal static string Serialize(SessionState state, bool blocked = false) => JsonSerializer.Serialize(new
    {
        schemaVersion = 1, userId = state.UserId.ToString("N"), sessionId = state.SessionId.ToString("N"), active = state.IsActive,
        blocked, absoluteExpiresAt = state.ExpiresAt.ToUniversalTime().ToString("O"), version = state.Version,
        sessionGeneration = state.SessionGeneration,
        operationId = state.OperationId.ToString("N"), complete = true
    });
}
