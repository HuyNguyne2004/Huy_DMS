using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Quota.DTOs;
using MediatR;

namespace CleanArchCqrs.Application.Features.Quota.Commands.CreateQuotaRequest;

/// <summary>
/// Yêu cầu tăng quota lưu trữ do người dùng hiện tại (requester) gửi lên cấp trên duyệt (BR-08).
/// RequesterId KHÔNG lấy từ client mà lấy server-side qua ICurrentUserService trong handler, để
/// tránh giả mạo danh tính.
/// </summary>
public record CreateQuotaRequestCommand(
    long RequestedAdditionalBytes,
    bool IsTemporary,
    DateTime? ExpiresAt,
    string Reason
) : IRequest<Result<QuotaRequestDto>>;
