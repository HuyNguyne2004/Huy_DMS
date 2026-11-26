using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Invitations.Commands.CancelInvitation;
using CleanArchCqrs.Application.Features.Invitations.Commands.ResendInvitation;
using CleanArchCqrs.Application.Features.Invitations.Queries.GetPendingInvitations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CleanArchCqrs.API.Controllers;

/// <summary>
/// Quản lý vòng đời lời mời tham gia Cloud-DMS (Unified Invitation Lifecycle).
/// Dùng chung cho cả 3 cấp quản trị: SystemAdmin, TenantAdmin, DepartmentAdmin.
/// </summary>
[Authorize]
[ApiController]
[Route("api/[controller]")]
public class InvitationsController : ApiControllerBase
{
    /// <summary>
    /// Lấy danh sách lời mời đang chờ theo phạm vi quyền (Scope Guard) của người gọi.
    /// </summary>
    [HttpGet("pending")]
    [ProducesResponseType(typeof(Result<PaginatedList<PendingInvitationDto>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult> GetPending([FromQuery] GetPendingInvitationsQuery query)
    {
        var result = await Sender.Send(query);
        return HandleInvitationResult(result);
    }

    /// <summary>
    /// Gửi lại thư mời kích hoạt tài khoản (cấp mới token 48 giờ).
    /// </summary>
    [HttpPost("{userId:guid}/resend")]
    [ProducesResponseType(typeof(Result<ResendInvitationResultDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult> Resend([FromRoute] Guid userId)
    {
        var result = await Sender.Send(new ResendInvitationCommand(userId));
        return HandleInvitationResult(result);
    }

    /// <summary>
    /// Hủy lời mời đang chờ và kích hoạt cơ chế Dọn dẹp Thông minh (Smart Cleanup).
    /// </summary>
    [HttpPost("{userId:guid}/cancel")]
    [ProducesResponseType(typeof(Result<CancelInvitationResultDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status404NotFound)]
    public async Task<ActionResult> Cancel([FromRoute] Guid userId)
    {
        var result = await Sender.Send(new CancelInvitationCommand(userId));
        return HandleInvitationResult(result);
    }

    private ActionResult HandleInvitationResult<T>(Result<T> result)
    {
        if (result.IsSuccess)
        {
            return Ok(result);
        }

        var error = result.Error ?? string.Empty;

        if (error.Contains("không có quyền", StringComparison.OrdinalIgnoreCase) ||
            error.Contains("chỉ có quyền", StringComparison.OrdinalIgnoreCase))
        {
            return StatusCode(StatusCodes.Status403Forbidden, result);
        }

        if (error.Contains("Không tìm thấy", StringComparison.OrdinalIgnoreCase))
        {
            return NotFound(result);
        }

        if (error.Contains("đợi ít nhất", StringComparison.OrdinalIgnoreCase) ||
            error.Contains("2 phút", StringComparison.OrdinalIgnoreCase))
        {
            Response.Headers.Append("Retry-After", "120");
            return StatusCode(StatusCodes.Status429TooManyRequests, result);
        }

        return BadRequest(result);
    }
}
