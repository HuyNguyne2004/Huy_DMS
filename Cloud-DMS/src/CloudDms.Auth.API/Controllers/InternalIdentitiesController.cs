using CloudDms.Auth.API.Authentication;
using CloudDms.Auth.Application.Features.Identities;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
namespace CloudDms.Auth.API.Controllers;
[ApiController]
[Route("internal/identities")]
[Authorize(Policy = ServiceCertificateAuthentication.ProvisioningPolicy)]
public sealed class InternalIdentitiesController(ISender sender) : ControllerBase
{
    [HttpPost("reset-password")]
    public async Task<ActionResult<IdentityProvisionResult>> Reset(ResetIdentityPasswordCommand command, CancellationToken ct)
    {
        try { return Accepted(await sender.Send(command, ct)); }
        catch (IdentityProvisionConflictException) { return Conflict(new { error = "identity_operation_conflict" }); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (ArgumentException) { return BadRequest(new { error = "invalid_credential_reset" }); }
    }

    [HttpGet("operations/{operationId:guid}")]
    public async Task<ActionResult<IdentityOperationStatus>> Status(Guid operationId, [FromQuery] Guid userId, CancellationToken ct)
    {
        try { return Ok(await sender.Send(new GetIdentityOperationQuery(operationId, userId), ct)); }
        catch (KeyNotFoundException) { return NotFound(); }
    }
    [HttpGet("{userId:guid}/activation")]
    public async Task<ActionResult<IdentityActivationState>> Activation(Guid userId, CancellationToken ct)
        => Ok(await sender.Send(new GetIdentityActivationQuery(userId), ct));

    [HttpPost("provision")]
    public async Task<ActionResult<IdentityProvisionResult>> Provision(ProvisionIdentityCommand command, CancellationToken ct)
    {
        try { return Ok(await sender.Send(command, ct)); }
        catch (IdentityProvisionConflictException) { return Conflict(new { error = "identity_provision_conflict" }); }
        catch (ArgumentException) { return BadRequest(new { error = "invalid_identity_provision" }); }
    }
}
