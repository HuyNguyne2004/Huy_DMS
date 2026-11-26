using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.TenantAdmin.Commands.SetUnscannedDownloadPolicy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.API.Controllers.Tenant;

/// <summary>
/// Cài đặt cho Tenant (TenantAdmin).
/// </summary>
[Route("api/tenants/{tenantId:guid}/settings")]
public class TenantSettingsController : ApiControllerBase
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public TenantSettingsController(IApplicationDbContext context, ICurrentUserService currentUserService)
    {
        _context = context;
        _currentUserService = currentUserService;
    }

    /// <summary>
    /// Lấy cài đặt hiện tại của Tenant (all settings).
    /// </summary>
    [Authorize(Roles = "TenantAdmin")]
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public Task<ActionResult> GetSettings([FromRoute] Guid tenantId, CancellationToken cancellationToken)
        => GetUnscannedDownloadSettings(tenantId, cancellationToken);

    /// <summary>
    /// Lấy cài đặt chính sách tải xuống file chưa quét virus của Tenant.
    /// </summary>
    [Authorize(Roles = "TenantAdmin")]
    [HttpGet("unscanned-download")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> GetUnscannedDownloadSettings([FromRoute] Guid tenantId, CancellationToken cancellationToken)
    {
        // Kiểm tra IDOR: tenantId trên route phải trùng tenant của người gọi
        if (_currentUserService.TenantId != tenantId)
            return Forbid();

        var tenant = await _context.Tenants
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == tenantId, cancellationToken);

        if (tenant == null)
            return NotFound();

        return Ok(new
        {
            tenant.AllowUnscannedLargeFileDownload
        });
    }

    public sealed record SetUnscannedDownloadRequest(bool Allow);

    /// <summary>
    /// Bật/tắt chính sách tải xuống file lớn chưa quét virus.
    /// </summary>
    [Authorize(Roles = "TenantAdmin")]
    [HttpPut("unscanned-download")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult> SetUnscannedDownload(
        [FromRoute] Guid tenantId,
        [FromBody] SetUnscannedDownloadRequest body,
        CancellationToken cancellationToken)
    {
        // Kiểm tra IDOR: tenantId trên route phải trùng tenant của người gọi
        if (_currentUserService.TenantId != tenantId)
            return Forbid();

        var result = await Sender.Send(new SetUnscannedDownloadPolicyCommand(body.Allow), cancellationToken);
        return result.IsSuccess ? Ok(result) : BadRequest(result);
    }
}
