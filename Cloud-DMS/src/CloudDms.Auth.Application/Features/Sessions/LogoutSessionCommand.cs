using MediatR;
namespace CloudDms.Auth.Application.Features.Sessions;
public sealed record LogoutSessionCommand(string? RefreshToken) : IRequest;
