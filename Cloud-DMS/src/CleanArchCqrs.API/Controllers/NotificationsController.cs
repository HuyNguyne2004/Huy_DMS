using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Notifications.Commands.MarkAllNotificationsRead;
using CleanArchCqrs.Application.Features.Notifications.Commands.MarkNotificationRead;
using CleanArchCqrs.Application.Features.Notifications.DTOs;
using CleanArchCqrs.Application.Features.Notifications.Queries.GetMyNotifications;
using CleanArchCqrs.Application.Features.Notifications.Queries.GetMyUnreadNotificationCount;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CleanArchCqrs.API.Controllers;

/// <summary>
/// Controller xử lý đọc và đánh dấu đã đọc thông báo in-app của người dùng hiện tại.
/// </summary>
[Authorize]
[ApiController]
[Route("api/notifications")]
public class NotificationsController : ApiControllerBase
{
    /// <summary>
    /// Lấy danh sách thông báo của người dùng hiện tại, mới nhất trước, phân trang.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(Result<PagedResult<NotificationDto>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result<PagedResult<NotificationDto>>), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<Result<PagedResult<NotificationDto>>>> GetMyNotifications(
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 20)
    {
        var result = await Sender.Send(new GetMyNotificationsQuery(pageNumber, pageSize));
        return HandleResult(result);
    }

    /// <summary>
    /// Đếm số thông báo chưa đọc của người dùng hiện tại.
    /// </summary>
    [HttpGet("unread-count")]
    [ProducesResponseType(typeof(Result<int>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result<int>), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<Result<int>>> GetUnreadCount()
    {
        var result = await Sender.Send(new GetMyUnreadNotificationCountQuery());
        return HandleResult(result);
    }

    /// <summary>
    /// Đánh dấu một thông báo cụ thể là đã đọc.
    /// </summary>
    [HttpPost("{id:guid}/read")]
    [ProducesResponseType(typeof(Result<bool>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result<bool>), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<Result<bool>>> MarkRead(Guid id)
    {
        var result = await Sender.Send(new MarkNotificationReadCommand(id));
        return HandleResult(result);
    }

    /// <summary>
    /// Đánh dấu tất cả thông báo chưa đọc của người dùng hiện tại là đã đọc.
    /// </summary>
    [HttpPost("read-all")]
    [ProducesResponseType(typeof(Result<int>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result<int>), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<Result<int>>> MarkAllRead()
    {
        var result = await Sender.Send(new MarkAllNotificationsReadCommand());
        return HandleResult(result);
    }
}
