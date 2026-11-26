namespace CloudDms.Auth.Application.Common.Models;
public sealed record SessionBlockContext(Guid SessionId, Guid OperationId, Guid ExpectedUserId, long ExpectedVersion);
public sealed record SessionBlockResult(bool IsNew, bool IsExpired, bool WasActive)
{
    public string Generation { get; init; } = string.Empty;
}
