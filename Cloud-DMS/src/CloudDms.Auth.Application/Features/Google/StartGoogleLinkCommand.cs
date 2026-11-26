using System.Security.Cryptography;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Models;
using MediatR;

namespace CloudDms.Auth.Application.Features.Google;

/// <summary>Starts the Google OAuth2 flow for linking an already-authenticated user's account.</summary>
public sealed record StartGoogleLinkCommand(Guid UserId) : IRequest<GoogleStartResult>;

public sealed class StartGoogleLinkCommandHandler(IGoogleOidcClient provider, IGoogleLinkStore store) : IRequestHandler<StartGoogleLinkCommand, GoogleStartResult>
{
    public async Task<GoogleStartResult> Handle(StartGoogleLinkCommand request, CancellationToken ct)
    {
        if (request.UserId == Guid.Empty) throw new Common.Exceptions.InvalidLoginException();
        var state = GoogleProof.Random();
        var value = new GoogleLoginState(GoogleProof.Random(), GoogleProof.Random(), GoogleProof.Random())
        {
            Mode = GoogleLoginMode.Link,
            LinkUserId = request.UserId
        };
        var url = await provider.BuildAuthorizationUrlAsync(state, value.Nonce, GoogleProof.Base64(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(value.Verifier))), ct);
        await store.SaveStateAsync(state, value, ct);
        return new(url) { CorrelationCookie = value.Correlation };
    }
}
