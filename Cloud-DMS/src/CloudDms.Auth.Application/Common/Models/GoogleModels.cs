namespace CloudDms.Auth.Application.Common.Models;
public sealed record GoogleIdentity(string Issuer, string Sub, string Email, bool EmailVerified, string? HostedDomain);
public enum GoogleLoginMode { Login, Link, Invitation }
public sealed record GoogleLoginState(string Correlation, string Verifier, string Nonce)
{
    public GoogleLoginMode Mode { get; init; } = GoogleLoginMode.Login;
    public Guid? LinkUserId { get; init; }
    public string? InvitationToken { get; init; }
}
/// <summary>Kept for backward compat with any remaining callers during migration; will be removed.</summary>
public sealed record GoogleLinkChallenge(Guid UserId, string Email, string Issuer, string Sub, long Version, long SessionGeneration);
public sealed record GoogleStartResult(string AuthorizationUrl) { public string CorrelationCookie { get; init; } = string.Empty; }
public sealed record GoogleLinkStatus(bool Linked, string? Email);
public sealed class GooglePolicyOptions { public string[] AllowedDomains { get; init; } = []; }
