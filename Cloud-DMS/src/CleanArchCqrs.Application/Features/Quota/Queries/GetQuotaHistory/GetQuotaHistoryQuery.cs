using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Quota.DTOs;
using MediatR;

namespace CleanArchCqrs.Application.Features.Quota.Queries.GetQuotaHistory;

/// <summary>
/// Xem lịch sử thay đổi quota (US-07, BR-11). Phân quyền server-side theo vai trò của người gọi hiện
/// tại — tham số <see cref="AccountId"/> chỉ dùng để LỌC THÊM trong phạm vi đã cho phép, KHÔNG được dùng
/// để bypass phạm vi (xem <c>GetQuotaHistoryQueryHandler</c>).
/// </summary>
public record GetQuotaHistoryQuery(
    Guid? AccountId,
    Guid? QuotaRequestId,
    DateTime? FromDate,
    DateTime? ToDate,
    int Page = 1,
    int PageSize = 20
) : IRequest<Result<PagedResult<QuotaHistoryDto>>>;
