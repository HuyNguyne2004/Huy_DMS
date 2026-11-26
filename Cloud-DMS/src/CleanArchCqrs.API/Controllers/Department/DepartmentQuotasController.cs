using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.AllocateDepartmentSharedQuota;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.AllocateUserStorageQuota;
using CleanArchCqrs.Application.Features.DepartmentAdmin.DTOs;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Queries.GetDepartmentQuotaBreakdown;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Queries.GetDepartmentSharedQuota;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Queries.GetDepartmentUsersStorageQuota;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CleanArchCqrs.API.Controllers.Department;

/// <summary>
/// Quản lý phân bổ, điều chỉnh và thu hồi hạn mức lưu trữ (Quota) cho thành viên trong phòng ban.
/// </summary>
[Route("api/department/{departmentId:guid}/quota")]
public class DepartmentQuotasController : ApiControllerBase
{
    /// <summary>
    /// Lấy danh sách thành viên trong phòng ban kèm thông tin hạn mức (Quota) và dung lượng đã dùng.
    /// </summary>
    /// <param name="departmentId">ID của Phòng ban.</param>
    [Authorize(Policy = "user.read")]
    [HttpGet("users")]
    [ProducesResponseType(typeof(Result<DepartmentUsersQuotaSummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> GetDepartmentUsersQuota([FromRoute] Guid departmentId)
    {
        var query = new GetDepartmentUsersStorageQuotaQuery(departmentId);
        var result = await Sender.Send(query);
        return HandleResult(result);
    }

    /// <summary>
    /// Điều chỉnh, cấp thêm hoặc thu hồi hạn mức lưu trữ (Quota) của một nhân viên trong phòng ban.
    /// </summary>
    /// <param name="departmentId">ID của Phòng ban.</param>
    /// <param name="userId">ID của người dùng/nhân viên.</param>
    /// <param name="request">Hạn mức điều chỉnh (tính bằng Bytes).</param>
    [Authorize(Policy = "storage.manage")]
    [HttpPut("users/{userId:guid}")]
    [ProducesResponseType(typeof(Result<UserStorageQuotaDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> AllocateUserQuota(
        [FromRoute] Guid departmentId,
        [FromRoute] Guid userId,
        [FromBody] AllocateUserQuotaRequest request)
    {
        var command = new AllocateUserStorageQuotaCommand(departmentId, userId, request.QuotaBytes);
        var result = await Sender.Send(command);
        return HandleResult(result);
    }
    /// <summary>
    /// Lấy thông tin hạn mức kho dùng chung của phòng ban.
    /// </summary>
    [Authorize(Policy = "user.read")]
    [HttpGet("shared")]
    [ProducesResponseType(typeof(Result<DepartmentSharedQuotaDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> GetSharedQuota([FromRoute] Guid departmentId)
    {
        var result = await Sender.Send(new GetDepartmentSharedQuotaQuery(departmentId));
        return HandleResult(result);
    }

    /// <summary>
    /// Lấy phân rã quota phòng ban: tổng, trưởng phòng, nhân viên, kho chung, tự do.
    /// </summary>
    /// <param name="departmentId">ID của Phòng ban.</param>
    [Authorize(Policy = "user.read")]
    [HttpGet("breakdown")]
    [ProducesResponseType(typeof(Result<DepartmentQuotaBreakdownDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> GetQuotaBreakdown([FromRoute] Guid departmentId)
    {
        var result = await Sender.Send(new GetDepartmentQuotaBreakdownQuery(departmentId));
        return HandleResult(result);
    }

    /// <summary>
    /// Đặt hạn mức kho dùng chung của phòng ban. Chỉ DepartmentAdmin của đúng phòng ban.
    /// </summary>
    [Authorize(Policy = "storage.manage")]
    [HttpPut("shared")]
    [ProducesResponseType(typeof(Result<DepartmentSharedQuotaDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> AllocateSharedQuota(
        [FromRoute] Guid departmentId,
        [FromBody] AllocateSharedQuotaRequest request)
    {
        var result = await Sender.Send(new AllocateDepartmentSharedQuotaCommand(departmentId, request.QuotaBytes));
        return HandleResult(result);
    }
}

public record AllocateUserQuotaRequest(long QuotaBytes);
public record AllocateSharedQuotaRequest(long QuotaBytes);
