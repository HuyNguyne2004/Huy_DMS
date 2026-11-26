using CleanArchCqrs.Application.Common.Models;
using MediatR;

namespace CleanArchCqrs.Application.Features.Quota.Commands.CancelQuotaRequest;

/// <summary>
/// Huỷ một yêu cầu tăng quota đang ở trạng thái Pending do chính người tạo gửi (BR-06).
/// </summary>
public record CancelQuotaRequestCommand(Guid RequestId) : IRequest<Result>;
