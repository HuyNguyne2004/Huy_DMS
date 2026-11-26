using CleanArchCqrs.Domain.Common;
using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Domain.Entities;

/// <summary>
/// Bảng ghi nhận trạng thái khoá quota — dùng để tránh gửi thông báo lặp.
/// Unique index (SubjectKind, SubjectId, Reason) đảm bảo mỗi lý do khoá chỉ lưu một lần cho mỗi đối tượng.
/// </summary>
public class QuotaLockNotice : BaseEntity
{
    public Guid? TenantId { get; set; }

    public LockSubjectKind SubjectKind { get; set; }
    public Guid SubjectId { get; set; }
    public LockNoticeReason Reason { get; set; }
}
