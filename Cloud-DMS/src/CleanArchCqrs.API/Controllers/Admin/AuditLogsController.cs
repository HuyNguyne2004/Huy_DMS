using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.AuditLogs.DTOs;
using CleanArchCqrs.Application.Features.SystemAdmin.Queries.GetSystemAuditLogs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System.Threading.Tasks;

namespace CleanArchCqrs.API.Controllers.Admin;

/// <summary>
/// System Admin - System Audit Logs Controller.
/// Cung cấp truy cập tra cứu nhật ký kiểm toán toàn hệ thống cho SystemAdmin.
/// Tự động loại trừ các thao tác file cá nhân vụn vặt để chống log pollution.
/// </summary>
[Authorize(Policy = "system.manage")]
[Route("api/admin/audit-logs")]
public class AuditLogsController : ApiControllerBase
{
    /// <summary>
    /// Lấy danh sách nhật ký kiểm toán cấp hệ thống (Platform, Tenant Lifecycle, Storage, Security).
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(Result<PaginatedList<AuditLogDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult> GetAuditLogs([FromQuery] GetSystemAuditLogsQuery query)
    {
        var result = await Sender.Send(query);
        return HandleResult(result);
    }
}
