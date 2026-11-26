using CleanArchCqrs.Domain.Common;
using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Domain.Entities;

/// <summary>
/// Lịch sử thay đổi quota — bảng append-only (BR-11).
/// KHÔNG được thêm bất kỳ Command/API Update hoặc Delete cho entity này — chỉ Insert (Add).
/// </summary>
public class QuotaHistory : BaseEntity
{
    public Guid AccountId { get; set; }
    public User Account { get; set; } = null!;

    public Guid? QuotaRequestId { get; set; }
    public QuotaRequest? QuotaRequest { get; set; }

    public QuotaHistoryEventType EventType { get; set; }

    public long OldQuotaBytes { get; set; }
    public long NewQuotaBytes { get; set; }

    public string? Note { get; set; }

    public DateTime OccurredAt { get; set; } = DateTime.UtcNow;
}
