namespace CloudDms.Auth.Application.Common.Models;
public sealed record LoginAttemptState(bool Allowed, int Failures, DateTimeOffset? LockedUntil)
{
    public int RetryAfterSeconds { get; init; }
}
