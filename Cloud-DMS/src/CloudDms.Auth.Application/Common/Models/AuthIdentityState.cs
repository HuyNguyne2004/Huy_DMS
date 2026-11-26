namespace CloudDms.Auth.Application.Common.Models;
public sealed record AuthIdentityState(Guid UserId, bool IsActive, bool Ready, long Version)
{
    public long SessionGeneration { get; init; }
}
