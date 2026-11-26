using CloudDms.Auth.Application.Common.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
namespace CloudDms.Auth.API.Controllers;

[ApiController, AllowAnonymous, Route("health")]
public sealed class HealthController(ISecurityReadiness readiness) : ControllerBase
{
    [HttpGet("live")]
    public IActionResult Live() => Ok(new { status = "live" });
    [HttpGet("ready")]
    public async Task<IActionResult> Ready(CancellationToken ct)
    {
        await readiness.AssertReadyAsync(ct);
        return Ok(new { status = "ready" });
    }
}
