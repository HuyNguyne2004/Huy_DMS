using CloudDms.Auth.Application.Common.Models;
namespace CloudDms.Auth.Application.Common.Interfaces;
public interface IGoogleOidcClient
{
    Task<string> BuildAuthorizationUrlAsync(string state, string nonce, string challenge, CancellationToken ct);
    Task<GoogleIdentity> ExchangeAndVerifyAsync(string code, string verifier, string nonce, CancellationToken ct);
}
