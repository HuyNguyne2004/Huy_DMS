using CloudDms.Auth.Application.Common.Interfaces;

namespace CloudDms.Auth.Infrastructure.Security;

public sealed class RedisReadiness(RedisSecurityClient client) : ISecurityReadiness
{
    public Task<string> AssertReadyAsync(CancellationToken ct) => client.AssertReadyAsync(ct);
}
