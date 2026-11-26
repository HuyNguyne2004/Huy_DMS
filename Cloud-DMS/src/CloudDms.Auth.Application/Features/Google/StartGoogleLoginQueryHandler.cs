using System.Security.Cryptography;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Models;
using MediatR;

namespace CloudDms.Auth.Application.Features.Google;
public sealed class StartGoogleLoginQueryHandler(IGoogleOidcClient provider, IGoogleLinkStore store) : IRequestHandler<StartGoogleLoginQuery, GoogleStartResult>
{
    public async Task<GoogleStartResult> Handle(StartGoogleLoginQuery request, CancellationToken ct)
    {
        var state = GoogleProof.Random();
        var value = new GoogleLoginState(GoogleProof.Random(), GoogleProof.Random(), GoogleProof.Random())
        {
            Mode = request.Mode,
            InvitationToken = request.InvitationToken
        };
        var url = await provider.BuildAuthorizationUrlAsync(state, value.Nonce, GoogleProof.Base64(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(value.Verifier))), ct);
        await store.SaveStateAsync(state, value, ct);
        return new(url) { CorrelationCookie = value.Correlation };
    }
}
