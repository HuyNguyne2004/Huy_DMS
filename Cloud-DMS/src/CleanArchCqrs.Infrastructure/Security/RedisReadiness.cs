using System.Text.Json;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;

namespace CleanArchCqrs.Infrastructure.Security;

public sealed class RedisReadiness(RedisSecurityClient redisSecurityClient) : ISecurityReadiness
{
    private const string ReadinessKey = "security:meta";
    private const string SchemaVersion = "1";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public Task<string> GetCurrentServerRunIdAsync(CancellationToken cancellationToken) =>
        redisSecurityClient.GetServerRunIdAsync(cancellationToken);

    public async Task<string> AssertReadyAsync(CancellationToken cancellationToken)
    {
        var firstRunId = await redisSecurityClient.GetServerRunIdAsync(cancellationToken);
        var metadataJson = await redisSecurityClient.ExecuteAsync(
            "get-readiness",
            new[] { ReadinessKey },
            Array.Empty<string>(),
            cancellationToken);
        var lastRunId = await redisSecurityClient.GetServerRunIdAsync(cancellationToken);

        if (!string.Equals(firstRunId, lastRunId, StringComparison.Ordinal))
        {
            throw new SecurityUnavailableException();
        }

        SecurityMetaJson? metadata;
        try
        {
            metadata = JsonSerializer.Deserialize<SecurityMetaJson>(metadataJson, JsonOptions);
        }
        catch (JsonException exception)
        {
            throw new SecurityUnavailableException(exception);
        }

        if (metadata is null || string.IsNullOrWhiteSpace(metadata.Generation))
        {
            throw new SecurityUnavailableException();
        }

        var generation = metadata.Generation;
        if (!string.Equals(metadata.State, "ready", StringComparison.Ordinal)
            || !string.Equals(metadata.ServerRunId, firstRunId, StringComparison.Ordinal)
            || metadata.SchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture) != SchemaVersion)
        {
            throw new SecurityUnavailableException();
        }

        return generation;
    }

    private sealed record SecurityMetaJson(
        string? Generation,
        string? State,
        string? ServerRunId,
        int SchemaVersion);

    public async Task SetReadyAsync(
        string generation,
        string serverRunId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(generation) || string.IsNullOrWhiteSpace(serverRunId))
        {
            throw new ArgumentException("A generation and Redis server run ID are required.");
        }

        var currentRunId = await redisSecurityClient.GetServerRunIdAsync(cancellationToken);
        if (!string.Equals(currentRunId, serverRunId, StringComparison.Ordinal))
        {
            throw new SecurityUnavailableException();
        }

        await redisSecurityClient.ExecuteAsync(
            "set-readiness",
            new[] { ReadinessKey },
            new[] { generation, serverRunId, SchemaVersion },
            cancellationToken);

        var verifiedRunId = await redisSecurityClient.GetServerRunIdAsync(cancellationToken);
        if (!string.Equals(verifiedRunId, serverRunId, StringComparison.Ordinal))
        {
            throw new SecurityUnavailableException();
        }
    }
}
