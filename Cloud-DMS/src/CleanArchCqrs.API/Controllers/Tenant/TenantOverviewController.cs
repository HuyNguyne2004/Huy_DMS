using CleanArchCqrs.Application.Features.TenantAdmin.DTOs;
using CleanArchCqrs.Application.Features.TenantAdmin.Queries.GetTenantOverviewSummary;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Threading.Tasks;

namespace CleanArchCqrs.API.Controllers.Tenant;

/// <summary>
/// Cung cấp dữ liệu thống kê tổng hợp (Overview Summary) của một Doanh nghiệp (Tenant).
/// Tối ưu 1 request duy nhất cho màn hình Dashboard Overview (BFF Pattern).
/// </summary>
[Route("api/tenant/{tenantId:guid}/overview-summary")]
public class TenantOverviewController : ApiControllerBase
{
    /// <summary>
    /// Lấy toàn bộ chỉ số tổng hợp của Tenant (Quota, số lượng phòng ban, user, files và phân loại dung lượng).
    /// </summary>
    [Authorize(Policy = "user.read")]
    [HttpGet]
    [HttpGet("/api/tenants/{tenantId:guid}/overview-summary")]
    [ProducesResponseType(typeof(TenantOverviewSummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<TenantOverviewSummaryDto>> GetOverviewSummary([FromRoute] Guid tenantId)
    {
        var result = await Sender.Send(new GetTenantOverviewSummaryQuery(tenantId));
        if (result == null)
            return NotFound(new { message = $"Không tìm thấy Tenant với ID {tenantId}" });

        return Ok(result);
    }
}
