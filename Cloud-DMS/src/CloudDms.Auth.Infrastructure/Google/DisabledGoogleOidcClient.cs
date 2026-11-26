using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Models;

namespace CloudDms.Auth.Infrastructure.Google;

internal sealed class DisabledGoogleOidcClient : IGoogleOidcClient
{
    public Task<string> BuildAuthorizationUrlAsync(string state, string nonce, string challenge, CancellationToken ct)
        => throw new InvalidOperationException("Google OIDC is not configured.");

    public Task<GoogleIdentity> ExchangeAndVerifyAsync(string code, string verifier, string nonce, CancellationToken ct)
        => throw new InvalidOperationException("Google OIDC is not configured.");
}

