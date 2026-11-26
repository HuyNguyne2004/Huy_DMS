using CloudDms.Auth.API.Security;
using CloudDms.Auth.Application.Features.Invitations;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
namespace CloudDms.Auth.API.Controllers;
[ApiController, AllowAnonymous, Route("api/auth/invitations")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class InvitationsController(ISender sender, RefreshCookieWriter cookies) : ControllerBase
{
    // Token in POST body keeps it out of query/access logs.
    [HttpPost("validate"), ServiceFilter(typeof(CsrfFilter))]
    public async Task<IActionResult> Validate(ValidateInvitationQuery request, CancellationToken ct) =>
        await sender.Send(request, ct) is { } r ? Ok(new { valid = true, email = r.Email, type = r.Type, expiresAt = r.ExpiresAt }) : BadRequest(new { code = "INVITATION_INVALID" });
    [HttpPost("accept"), ServiceFilter(typeof(CsrfFilter))]
    public async Task<IActionResult> Accept(AcceptInvitationCommand request, CancellationToken ct)
    {
        var tokens = await sender.Send(request, ct); cookies.Write(Response, tokens);
        return Ok(new { accessToken = tokens.Access.AccessToken, expiresAt = tokens.Access.ExpiresAt, userId = tokens.UserId });
    }
}
