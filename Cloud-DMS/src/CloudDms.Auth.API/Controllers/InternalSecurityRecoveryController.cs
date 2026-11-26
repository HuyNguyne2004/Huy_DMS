using CloudDms.Auth.API.Authentication;
using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using Microsoft.Extensions.Logging;

namespace CloudDms.Auth.API.Controllers;
[ApiController, Route("internal/security-recovery"), Authorize(Policy = ServiceCertificateAuthentication.RecoveryPolicy)]
public sealed class InternalSecurityRecoveryController(IAuthSecurityRecoveryService recovery, ILogger<InternalSecurityRecoveryController> logger) : ControllerBase
{
    private string Owner => User.FindFirst(ServiceCertificateAuthentication.FingerprintClaim)?.Value ?? throw new AuthRecoveryOwnershipException();
    [HttpPost("prepare")]
    public Task<IActionResult> Prepare(AuthRecoveryRequest request, CancellationToken ct) => RespondAsync(async () => Ok(await recovery.PrepareAsync(request, Owner, ct)));
    [HttpPost("verify")]
    public Task<IActionResult> Verify(AuthRecoveryVerifyRequest request, CancellationToken ct) => RespondAsync(async () => Ok(await recovery.VerifyExistingAsync(request.Request, request.AuthWatermark, Owner, ct)));
    [HttpPost("{leaseId}/approve")]
    public Task<IActionResult> Approve(string leaseId, CancellationToken ct) => ControlAsync(leaseId, () => recovery.ApproveAsync(leaseId, Owner, ct));
    [HttpPost("{leaseId}/renew")]
    public Task<IActionResult> Renew(string leaseId, CancellationToken ct) => RespondAsync(async () =>
    { Validate(leaseId); return Ok(await recovery.RenewAsync(leaseId, Owner, ct)); });
    [HttpPost("{leaseId}/abort")]
    public Task<IActionResult> Abort(string leaseId, CancellationToken ct) => ControlAsync(leaseId, () => recovery.AbortAsync(leaseId, Owner, ct));
    [HttpPost("{leaseId}/dispose")]
    public Task<IActionResult> DisposeLease(string leaseId, CancellationToken ct) => ControlAsync(leaseId, () => recovery.DisposeLeaseAsync(leaseId, Owner, ct));
    [HttpDelete("orphaned-outbox-messages")]
    public Task<IActionResult> PurgeOrphanedOutboxMessages(CancellationToken ct) =>
        RespondAsync(async () => Ok(new { deleted = await recovery.PurgeOrphanedOutboxMessagesAsync(ct) }));

    private Task<IActionResult> ControlAsync(string leaseId, Func<Task> action) => RespondAsync(async () => { Validate(leaseId); await action(); return NoContent(); });
    private static void Validate(string id) { if (!Guid.TryParseExact(id, "N", out var guid) || guid.ToString("N") != id) throw new ArgumentException("Invalid lease."); }
    private async Task<IActionResult> RespondAsync(Func<Task<IActionResult>> action)
    {
        try { return await action(); }
        catch (AuthRecoveryOwnershipException) { return Forbid(); }
        catch (ArgumentException) { return BadRequest(new { error = "invalid_recovery_request" }); }
        catch (SecurityUnavailableException ex)
        {
            logger.LogError(ex, "Auth recovery error: {Message}", ex.Message);
            return StatusCode(503, new { error = "security_unavailable" });
        }
    }
}
