using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Quota.DTOs;
using MediatR;

namespace CleanArchCqrs.Application.Features.Quota.Commands.DecideQuotaRequest;

/// <summary>
/// Duyệt đủ hoặc duyệt một phần một yêu cầu tăng quota (T-19, T-20, T-22).
/// ApprovedAdditionalBytes == RequestedAdditionalBytes → Approved; 0 &lt; ... &lt; Requested → PartiallyApproved.
/// Duyệt 0 byte không hợp lệ — dùng RejectQuotaRequestCommand (T-21).
/// Khi target là Tenant, bắt buộc phải có <see cref="StorageProviderId"/>.
/// </summary>
public record DecideQuotaRequestCommand(
    Guid RequestId,
    long ApprovedAdditionalBytes,
    Guid? StorageProviderId = null
) : IRequest<Result<QuotaRequestDto>>;
