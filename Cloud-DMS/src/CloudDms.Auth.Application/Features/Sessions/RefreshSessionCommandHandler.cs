using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Models;
using MediatR;
namespace CloudDms.Auth.Application.Features.Sessions;
public sealed class RefreshSessionCommandHandler(IAuthSessionService sessions) : IRequestHandler<RefreshSessionCommand, SessionTokens>
{
    public Task<SessionTokens> Handle(RefreshSessionCommand request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.RefreshToken)) throw new InvalidRefreshTokenException();
        return sessions.RotateAsync(request.RefreshToken, ct);
    }
}
