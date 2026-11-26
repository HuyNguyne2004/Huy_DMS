using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Quota.DTOs;
using MediatR;

namespace CleanArchCqrs.Application.Features.Quota.Queries.GetPendingQuotaRequestsForApprover;

/// <summary>
/// Danh sách yêu cầu tăng quota đang chờ người dùng hiện tại duyệt (T-18, US-03).
/// </summary>
public record GetPendingQuotaRequestsForApproverQuery() : IRequest<Result<List<PendingQuotaRequestDto>>>;
