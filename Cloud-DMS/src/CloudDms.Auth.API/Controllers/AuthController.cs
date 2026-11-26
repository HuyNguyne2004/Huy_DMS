using CloudDms.Auth.API.Security;
using CloudDms.Auth.Application.Common.Models;
using CloudDms.Auth.Application.Features.Login;
using CloudDms.Auth.Application.Features.Sessions;
using MediatR;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
namespace CloudDms.Auth.API.Controllers;
[ApiController, AllowAnonymous, Route("api/auth")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AuthController(ISender sender, RefreshCookieWriter cookies, IAntiforgery antiforgery) : ControllerBase
{
    [HttpGet("csrf")]
    public IActionResult Csrf() => Ok(new { requestToken = antiforgery.GetAndStoreTokens(HttpContext).RequestToken });
    [HttpPost("login"), ServiceFilter(typeof(CsrfFilter))]
    public async Task<IActionResult> Login(LoginCommand command, CancellationToken ct) => Write(await sender.Send(command, ct));
    [HttpPost("refresh"), ServiceFilter(typeof(CsrfFilter))]
    public async Task<IActionResult> Refresh(CancellationToken ct)
    {
        var refresh = Request.Cookies[RefreshCookieWriter.Name];
        return Write(await sender.Send(new RefreshSessionCommand(refresh), ct));
    }
    [HttpPost("logout"), ServiceFilter(typeof(CsrfFilter))]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        var refresh = Request.Cookies[RefreshCookieWriter.Name];
        await sender.Send(new LogoutSessionCommand(refresh), ct);
        cookies.Clear(Response); return NoContent();
    }
    private IActionResult Write(SessionTokens tokens)
    {
        cookies.Write(Response, tokens);
        return Ok(new { accessToken = tokens.Access.AccessToken, expiresAt = tokens.Access.ExpiresAt, userId = tokens.UserId });
    }
}
