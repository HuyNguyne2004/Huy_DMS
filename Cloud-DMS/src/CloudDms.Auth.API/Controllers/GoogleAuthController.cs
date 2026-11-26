using CloudDms.Auth.API.Security;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Models;
using CloudDms.Auth.Application.Features.Google;
using CloudDms.Auth.Infrastructure.Google;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
namespace CloudDms.Auth.API.Controllers;
[ApiController, AllowAnonymous, Route("api/auth/google")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class GoogleAuthController(ISender sender, RefreshCookieWriter refresh, GoogleOidcOptions options, IAccessTokenValidator tokenValidator) : ControllerBase
{
    public const string CorrelationName = "__Host-google-correlation";
    private static CookieOptions Cookie() => new() { Secure = true, HttpOnly = true, SameSite = SameSiteMode.Lax, Path = "/", MaxAge = TimeSpan.FromMinutes(5), IsEssential = true };

    [HttpGet("start")]
    public async Task<IActionResult> Start([FromQuery] string? mode, [FromQuery] string? invitation, CancellationToken ct)
    {
        var loginMode = mode?.ToLowerInvariant() switch
        {
            "link" => GoogleLoginMode.Link,
            "invitation" => GoogleLoginMode.Invitation,
            _ => GoogleLoginMode.Login
        };
        GoogleStartResult result;
        if (loginMode == GoogleLoginMode.Link)
        {
            var userId = ExtractUserId();
            if (userId == Guid.Empty) return Unauthorized();
            result = await sender.Send(new StartGoogleLinkCommand(userId), ct);
        }
        else
        {
            result = await sender.Send(new StartGoogleLoginQuery(loginMode, invitation), ct);
        }
        Response.Cookies.Append(CorrelationName, result.CorrelationCookie, Cookie());
        return Redirect(result.AuthorizationUrl);
    }

    [HttpGet("callback")]
    public async Task<IActionResult> Callback([FromQuery] string? code, [FromQuery] string? state, CancellationToken ct)
    {
        var correlation = Request.Cookies[CorrelationName];
        Response.Cookies.Delete(CorrelationName, Cookie());
        var tokens = await sender.Send(new CompleteGoogleLoginCommand(code ?? "", state ?? "", correlation ?? ""), ct);
        refresh.Write(Response, tokens);
        return Redirect(options.FrontendCallback);
    }

    [HttpGet("status")]
    public async Task<IActionResult> Status(CancellationToken ct)
    {
        var userId = ExtractUserId();
        if (userId == Guid.Empty) return Unauthorized();
        var status = await sender.Send(new GetGoogleLinkStatusQuery(userId), ct);
        return Ok(new { linked = status.Linked, email = status.Email });
    }

    private Guid ExtractUserId()
    {
        var auth = Request.Headers.Authorization.ToString();
        if (!auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return Guid.Empty;
        var token = auth["Bearer ".Length..].Trim();
        return tokenValidator.Validate(token) ?? Guid.Empty;
    }
}
