using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Quota.DTOs;
using MediatR;

namespace CleanArchCqrs.Application.Features.Quota.Commands.RejectQuotaRequest;

/// <summary>
/// Từ chối một yêu cầu tăng quota đang chờ duyệt (T-21, BR-07 — bắt buộc có lý do).
/// </summary>
public record RejectQuotaRequestCommand(Guid RequestId, string RejectionReason) : IRequest<Result<QuotaRequestDto>>;
