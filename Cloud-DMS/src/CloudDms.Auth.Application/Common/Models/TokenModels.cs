namespace CloudDms.Auth.Application.Common.Models;
public sealed record AccessTokenResult(string AccessToken, DateTimeOffset ExpiresAt);
// Chỉ dùng nội bộ Application; API không serialize refresh token này vào JSON.
public sealed record SessionTokens(AccessTokenResult Access, string RefreshToken, DateTimeOffset SessionExpiresAt)
{
    public Guid UserId { get; init; }
}
