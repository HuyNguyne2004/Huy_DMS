namespace CloudDms.Auth.Application.Common.Exceptions;
public sealed class LoginLockedException(int retryAfterSeconds) : Exception("Authentication failed.")
{
    public int RetryAfterSeconds { get; } = Math.Max(1, retryAfterSeconds);
}
