using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Quota.Commands.SetQuotaRequestFeatureEnabled;
using CleanArchCqrs.Application.Features.Quota.Queries.GetQuotaFeatureMetrics;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.GrantTenantStorageQuota;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.ReduceTenantStorageQuota;
using CleanArchCqrs.Application.Features.SystemAdmin.DTOs;
using CleanArchCqrs.Application.Features.SystemAdmin.Queries.GetTenantStorageQuota;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CleanArchCqrs.API.Controllers.Admin;

public record GrantQuotaRequest(Guid StorageProviderId, long Bytes);
public record ReduceQuotaRequest(long Bytes);
public record AllocateTenantQuotaRequest(Guid StorageProviderId, long QuotaBytes);

/// <summary>Body cho PUT api/admin/tenants/{tenantId}/quota-request-feature (T-45).</summary>
public record SetQuotaRequestFeatureEnabledRequest(bool Enabled);

/// <summary>
/// Quản lý phân bổ hạn mức lưu trữ (Quota) cho từng Tenant/Doanh nghiệp.
/// Dành cho System Admin thực hiện cấp Quota từ Cloud Storage Pool.
/// </summary>
[Authorize(Policy = "system.manage")]
[Route("api/admin/tenants/{tenantId:guid}/quota")]
public class TenantQuotaController : ApiControllerBase
{
    /// <summary>
    /// Lấy thông tin hạn mức Quota và dung lượng đã dùng của Tenant.
    /// </summary>
    [Authorize(Policy = "system.manage")]
    [HttpGet]
    [ProducesResponseType(typeof(TenantStorageQuotaDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<TenantStorageQuotaDto>> GetTenantQuota(Guid tenantId)
    {
        var result = await Sender.Send(new GetTenantStorageQuotaQuery(tenantId));
        if (result == null)
            return NotFound(new { message = $"Không tìm thấy Tenant với ID {tenantId}" });

        return Ok(result);
    }

    /// <summary>
    /// Điều chỉnh hạn mức Quota cho Tenant (tự động tính toán cấp thêm hoặc bớt).
    /// </summary>
    [Authorize(Policy = "system.manage")]
    [HttpPut]
    [ProducesResponseType(typeof(TenantStorageQuotaDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<TenantStorageQuotaDto>> AllocateTenantQuota(
        Guid tenantId,
        [FromBody] AllocateTenantQuotaRequest request)
    {
        var current = await Sender.Send(new GetTenantStorageQuotaQuery(tenantId));
        if (current == null)
            return NotFound(new { message = $"Không tìm thấy Tenant với ID {tenantId}" });

        long currentBytes = current.StorageQuotaBytes;
        if (request.QuotaBytes > currentBytes)
        {
            long delta = request.QuotaBytes - currentBytes;
            var result = await Sender.Send(new GrantTenantStorageQuotaCommand(tenantId, request.StorageProviderId, delta));
            return Ok(result);
        }
        else if (request.QuotaBytes < currentBytes)
        {
            long delta = currentBytes - request.QuotaBytes;
            var result = await Sender.Send(new ReduceTenantStorageQuotaCommand(tenantId, delta));
            return Ok(result);
        }

        return Ok(current);
    }

    /// <summary>
    /// Cấp thêm Quota cho Tenant trên một tài khoản lưu trữ.
    /// </summary>
    [Authorize(Policy = "system.manage")]
    [HttpPost("grant")]
    [ProducesResponseType(typeof(TenantStorageQuotaDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<TenantStorageQuotaDto>> GrantQuota(
        Guid tenantId,
        [FromBody] GrantQuotaRequest request)
    {
        var result = await Sender.Send(new GrantTenantStorageQuotaCommand(tenantId, request.StorageProviderId, request.Bytes));
        return Ok(result);
    }

    /// <summary>
    /// Bớt Quota của Tenant.
    /// </summary>
    [Authorize(Policy = "system.manage")]
    [HttpPost("reduce")]
    [ProducesResponseType(typeof(TenantStorageQuotaDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<TenantStorageQuotaDto>> ReduceQuota(
        Guid tenantId,
        [FromBody] ReduceQuotaRequest request)
    {
        var result = await Sender.Send(new ReduceTenantStorageQuotaCommand(tenantId, request.Bytes));
        return Ok(result);
    }

    /// <summary>
    /// T-45: SystemAdmin bật/tắt feature flag yêu cầu tăng quota (QuotaRequestsController) cho một tenant.
    /// Mặc định tắt cho mọi tenant — bật tay từng tenant ("bật dần").
    /// </summary>
    [Authorize(Policy = "system.manage")]
    [HttpPut("/api/admin/tenants/{tenantId:guid}/quota-request-feature")]
    [ProducesResponseType(typeof(Result), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<Result>> SetQuotaRequestFeatureEnabled(
        Guid tenantId,
        [FromBody] SetQuotaRequestFeatureEnabledRequest request)
    {
        var result = await Sender.Send(new SetQuotaRequestFeatureEnabledCommand(tenantId, request.Enabled));
        return HandleResult(result);
    }

    /// <summary>
    /// T-47: số liệu theo dõi feature yêu cầu tăng quota sau khi bật, dành riêng SystemAdmin (không theo
    /// tenant cụ thể — tổng hợp toàn hệ thống).
    /// </summary>
    [Authorize(Policy = "system.manage")]
    [HttpGet("/api/admin/quota-requests/metrics")]
    [ProducesResponseType(typeof(Result<QuotaFeatureMetricsDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result<QuotaFeatureMetricsDto>), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<Result<QuotaFeatureMetricsDto>>> GetQuotaFeatureMetrics(
        [FromQuery] DateTime? fromDate,
        [FromQuery] DateTime? toDate)
    {
        var result = await Sender.Send(new GetQuotaFeatureMetricsQuery(fromDate, toDate));
        return HandleResult(result);
    }
}
