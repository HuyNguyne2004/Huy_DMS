using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Application.Features.Quota.DTOs;

/// <summary>
/// DTO cho một bản ghi lịch sử thay đổi quota (US-07, BR-11).
/// Khi <see cref="QuotaRequestId"/> != null, các field "người yêu cầu/người duyệt/loại quota/mức yêu
/// cầu/trạng thái/lý do/thời hạn" được JOIN từ <c>QuotaRequest</c>. Khi null (InitialGrant — cấp ban đầu
/// không gắn request), các field đó để null.
/// </summary>
public record QuotaHistoryDto(
    Guid Id,
    Guid AccountId,
    string? AccountFullName,
    string? AccountEmail,
    Guid? QuotaRequestId,
    QuotaHistoryEventType EventType,
    long OldQuotaBytes,
    long NewQuotaBytes,
    string? Note,
    DateTime OccurredAt,

    // Các field dưới đây chỉ có giá trị khi QuotaRequestId != null (JOIN từ QuotaRequest).
    Guid? RequesterId,
    string? RequesterFullName,
    Guid? ApproverId,
    string? ApproverFullName,
    string? QuotaType,
    long? RequestedAdditionalBytes,
    long? ApprovedAdditionalBytes,
    bool? IsTemporary,
    DateTime? ExpiresAt,
    QuotaRequestStatus? Status,
    string? Reason,
    string? RejectionReason);
