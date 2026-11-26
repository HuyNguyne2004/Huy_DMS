using CleanArchCqrs.Application.Users.Queries.GetMe;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CleanArchCqrs.API.Controllers;

[ApiController]
[Route("api/me")]
[Authorize]
public sealed class MeController : ApiControllerBase
{
    [HttpGet]
    public async Task<ActionResult<MeDto>> GetMe(CancellationToken cancellationToken)
    {
        var result = await Sender.Send(new GetMeQuery(), cancellationToken);
        if (result is null)
            return Unauthorized();
        return Ok(result);
    }
}
