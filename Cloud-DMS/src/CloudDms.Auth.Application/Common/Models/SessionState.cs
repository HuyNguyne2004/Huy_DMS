namespace CloudDms.Auth.Application.Common.Models;
public sealed record SessionState(Guid UserId, Guid SessionId, bool IsActive, DateTimeOffset ExpiresAt, long Version)
{
    public Guid OperationId { get; init; }
    public long SessionGeneration { get; init; }
    public string Generation { get; init; } = string.Empty;
}
