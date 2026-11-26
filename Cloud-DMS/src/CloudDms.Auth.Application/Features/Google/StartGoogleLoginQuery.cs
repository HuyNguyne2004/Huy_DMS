using CloudDms.Auth.Application.Common.Models;
using MediatR;
namespace CloudDms.Auth.Application.Features.Google;
public sealed record StartGoogleLoginQuery(GoogleLoginMode Mode = GoogleLoginMode.Login, string? InvitationToken = null) : IRequest<GoogleStartResult>;
