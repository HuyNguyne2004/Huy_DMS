using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Application.Features.Quota.DTOs;

/// <summary>
/// Một dòng trong danh sách chờ duyệt của người duyệt: kèm thông tin người yêu cầu, nguồn cấp quota
/// và các cờ giúp màn hình duyệt hiển thị đúng hành động.
/// </summary>
public sealed record PendingQuotaRequestDto(
    Guid Id,
    Guid RequesterId,
    string RequesterName,
    string RequesterEmail,
    string? RequesterRole,
    Guid? RequesterDepartmentId,
    string? RequesterDepartmentName,
    Guid ApproverId,
    string ApproverName,
    string QuotaType,
    long? CurrentQuotaBytes,
    long RequestedAdditionalBytes,
    bool IsTemporary,
    DateTime? ExpiresAt,
    string Reason,
    QuotaRequestStatus Status,
    DateTime CreatedAt,
    bool EscalatedForOverdue,
    long? SourceRemainingBytes,
    bool ViewerOwnsSource,
    bool ViewerHasPendingRequest);
