using CloudDms.Auth.Application.Common.Models;
using MediatR;
namespace CloudDms.Auth.Application.Features.Login;
public sealed record LoginCommand(string Email, string Password) : IRequest<SessionTokens>;
