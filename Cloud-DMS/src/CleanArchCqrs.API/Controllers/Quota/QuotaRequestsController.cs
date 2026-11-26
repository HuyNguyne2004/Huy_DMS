using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Quota.Commands.CancelQuotaRequest;
using CleanArchCqrs.Application.Features.Quota.Commands.CreateQuotaRequest;
using CleanArchCqrs.Application.Features.Quota.Commands.DecideQuotaRequest;
using CleanArchCqrs.Application.Features.Quota.Commands.RejectQuotaRequest;
using CleanArchCqrs.Application.Features.Quota.DTOs;
using CleanArchCqrs.Application.Features.Quota.Queries.GetPendingQuotaRequestsForApprover;
using CleanArchCqrs.Application.Features.Quota.Queries.GetQuotaHistory;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CleanArchCqrs.API.Controllers.Quota;

/// <summary>
/// Controller xử lý tạo, huỷ, duyệt và từ chối yêu cầu tăng quota lưu trữ (US-01, US-02, US-03).
/// Mọi role đã đăng nhập đều có thể gửi/huỷ yêu cầu của chính mình; SystemAdmin bị chặn tạo yêu cầu
/// (không có cấp trên để duyệt), việc này kiểm tra trong handler. Duyệt/từ chối chỉ
/// thực hiện được bởi người có thẩm quyền theo cơ cấu tổ chức (kiểm tra trong handler).
/// </summary>
[Authorize]
[ApiController]
[Route("api/quota/requests")]
public class QuotaRequestsController : ApiControllerBase
{
    /// <summary>
    /// Tạo một yêu cầu tăng quota lưu trữ mới (US-01).
    /// </summary>
    [HttpPost]
    [ProducesResponseType(typeof(Result<QuotaRequestDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result<QuotaRequestDto>), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<Result<QuotaRequestDto>>> Create([FromBody] CreateQuotaRequestCommand command)
    {
        var result = await Sender.Send(command);
        return HandleResult(result);
    }

    /// <summary>
    /// Huỷ một yêu cầu tăng quota đang chờ duyệt do chính người dùng hiện tại tạo (US-02).
    /// </summary>
    [HttpPost("{requestId:guid}/cancel")]
    [ProducesResponseType(typeof(Result), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<Result>> Cancel(Guid requestId)
    {
        var result = await Sender.Send(new CancelQuotaRequestCommand(requestId));
        return HandleResult(result);
    }

    /// <summary>
    /// Danh sách yêu cầu đang chờ chính người dùng hiện tại duyệt, cũ nhất trước (T-18).
    /// </summary>
    [HttpGet("pending-for-me")]
    [ProducesResponseType(typeof(Result<List<PendingQuotaRequestDto>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result<List<PendingQuotaRequestDto>>), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<Result<List<PendingQuotaRequestDto>>>> GetPendingForMe()
    {
        var result = await Sender.Send(new GetPendingQuotaRequestsForApproverQuery());
        return HandleResult(result);
    }

    /// <summary>
    /// Duyệt đủ hoặc duyệt một phần một yêu cầu (T-19, T-20, T-22).
    /// </summary>
    [HttpPost("{requestId:guid}/decide")]
    [ProducesResponseType(typeof(Result<QuotaRequestDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result<QuotaRequestDto>), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<Result<QuotaRequestDto>>> Decide(Guid requestId, [FromBody] DecideQuotaRequestBody body)
    {
        var result = await Sender.Send(new DecideQuotaRequestCommand(requestId, body.ApprovedAdditionalBytes, body.StorageProviderId));
        return HandleResult(result);
    }

    /// <summary>
    /// Từ chối một yêu cầu, bắt buộc có lý do (T-21, BR-07).
    /// </summary>
    [HttpPost("{requestId:guid}/reject")]
    [ProducesResponseType(typeof(Result<QuotaRequestDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result<QuotaRequestDto>), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<Result<QuotaRequestDto>>> Reject(Guid requestId, [FromBody] RejectQuotaRequestBody body)
    {
        var result = await Sender.Send(new RejectQuotaRequestCommand(requestId, body.RejectionReason));
        return HandleResult(result);
    }

    /// <summary>
    /// Xem lịch sử thay đổi quota (US-07, BR-11, T-32). Phân quyền server-side theo vai trò của người
    /// gọi hiện tại (ICurrentUserService) — tham số AccountId chỉ dùng để lọc thêm trong phạm vi đã cho
    /// phép, KHÔNG thể dùng để xem lịch sử ngoài phạm vi (SystemAdmin: tất cả; TenantAdmin: tổ chức của
    /// mình; DepartmentAdmin: phòng ban của mình; Employee: chỉ chính mình).
    /// </summary>
    [HttpGet("history")]
    [ProducesResponseType(typeof(Result<PagedResult<QuotaHistoryDto>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result<PagedResult<QuotaHistoryDto>>), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<Result<PagedResult<QuotaHistoryDto>>>> GetHistory(
        [FromQuery] Guid? accountId,
        [FromQuery] Guid? quotaRequestId,
        [FromQuery] DateTime? fromDate,
        [FromQuery] DateTime? toDate,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20)
    {
        var result = await Sender.Send(new GetQuotaHistoryQuery(accountId, quotaRequestId, fromDate, toDate, page, pageSize));
        return HandleResult(result);
    }
}

/// <summary>Body cho POST api/quota/requests/{requestId}/decide (RequestId lấy từ route).</summary>
public record DecideQuotaRequestBody(long ApprovedAdditionalBytes, Guid? StorageProviderId = null);

/// <summary>Body cho POST api/quota/requests/{requestId}/reject (RequestId lấy từ route).</summary>
public record RejectQuotaRequestBody(string RejectionReason);
