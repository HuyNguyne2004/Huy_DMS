using CloudDms.Auth.Application.Common.Models;
using MediatR;
namespace CloudDms.Auth.Application.Features.Sessions;
public sealed record RefreshSessionCommand(string? RefreshToken) : IRequest<SessionTokens>;
