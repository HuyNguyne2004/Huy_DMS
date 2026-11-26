using CloudDms.Auth.API.Authentication;
using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
namespace CloudDms.Auth.API.Controllers;
[ApiController, Route("internal/sessions"), Authorize(Policy = ServiceCertificateAuthentication.RecoveryPolicy)]
public sealed class InternalSessionsController(IAuthSecurityRecoveryService recovery) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Snapshot([FromQuery] string leaseId, [FromQuery] string? cursor, CancellationToken ct)
    {
        try
        {
            if (!Guid.TryParseExact(leaseId, "N", out var id) || id.ToString("N") != leaseId) return BadRequest();
            var owner = User.FindFirst(ServiceCertificateAuthentication.FingerprintClaim)?.Value ?? throw new AuthRecoveryOwnershipException();
            return Ok(await recovery.SnapshotAsync(leaseId, owner, cursor, ct));
        }
        catch (AuthRecoveryOwnershipException) { return Forbid(); }
        catch (ArgumentException) { return BadRequest(); }
        catch (SecurityUnavailableException) { return StatusCode(503); }
    }
}
