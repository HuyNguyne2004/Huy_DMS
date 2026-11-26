using CloudDms.Auth.Application.Common.Interfaces;
using MediatR;
namespace CloudDms.Auth.Application.Features.Sessions;
public sealed class LogoutSessionCommandHandler(IAuthSessionService sessions) : IRequestHandler<LogoutSessionCommand>
{
    public Task Handle(LogoutSessionCommand request, CancellationToken ct) =>
        string.IsNullOrWhiteSpace(request.RefreshToken) ? Task.CompletedTask : sessions.RevokeAsync(request.RefreshToken, ct);
}
