using CleanArchCqrs.Domain.Common;
using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Domain.Entities;

/// <summary>
/// Quota tạm thời được cấp từ một QuotaRequest đã duyệt (toàn phần hoặc một phần), có thời hạn.
/// </summary>
public class QuotaGrant : BaseEntity
{
    public Guid QuotaRequestId { get; set; }
    public QuotaRequest QuotaRequest { get; set; } = null!;

    public Guid AccountId { get; set; }
    public User Account { get; set; } = null!;

    // Final review I-1: field quota đã được tăng lúc duyệt (giá trị trong QuotaGrantTargetKind) và Id của
    // User/Department/Tenant tương ứng. Worker hết hạn trừ đúng field này, không resolve lại theo role hiện tại.
    public string TargetKind { get; set; } = string.Empty;
    public Guid TargetEntityId { get; set; }

    public long GrantedBytes { get; set; }
    public DateTime ExpiresAt { get; set; }

    public QuotaGrantStatus Status { get; set; } = QuotaGrantStatus.Active;
}
