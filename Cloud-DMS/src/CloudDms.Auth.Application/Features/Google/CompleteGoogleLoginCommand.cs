using CloudDms.Auth.Application.Common.Models;
using MediatR;
namespace CloudDms.Auth.Application.Features.Google;
public sealed record CompleteGoogleLoginCommand(string Code, string State, string CorrelationCookie) : IRequest<SessionTokens>;
