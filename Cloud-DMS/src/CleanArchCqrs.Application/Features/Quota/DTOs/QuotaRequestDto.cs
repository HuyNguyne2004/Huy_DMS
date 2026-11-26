using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Application.Features.Quota.DTOs;

/// <summary>
/// DTO trả về cho client sau khi tạo/truy vấn một yêu cầu tăng quota.
/// </summary>
public record QuotaRequestDto(
    Guid Id,
    Guid RequesterId,
    Guid ApproverId,
    string QuotaType,
    long CurrentQuotaBytes,
    long RequestedAdditionalBytes,
    long? ApprovedAdditionalBytes,
    bool IsTemporary,
    DateTime? ExpiresAt,
    string Reason,
    QuotaRequestStatus Status,
    DateTime? DecidedAt,
    Guid? DecidedByUserId,
    string? RejectionReason,
    DateTime CreatedAt)
{
    public static QuotaRequestDto FromEntity(QuotaRequest entity) => new(
        Id: entity.Id,
        RequesterId: entity.RequesterId,
        ApproverId: entity.ApproverId,
        QuotaType: entity.QuotaType,
        CurrentQuotaBytes: entity.CurrentQuotaBytes,
        RequestedAdditionalBytes: entity.RequestedAdditionalBytes,
        ApprovedAdditionalBytes: entity.ApprovedAdditionalBytes,
        IsTemporary: entity.IsTemporary,
        ExpiresAt: entity.ExpiresAt,
        Reason: entity.Reason,
        Status: entity.Status,
        DecidedAt: entity.DecidedAt,
        DecidedByUserId: entity.DecidedByUserId,
        RejectionReason: entity.RejectionReason,
        CreatedAt: entity.CreatedAt);
}
