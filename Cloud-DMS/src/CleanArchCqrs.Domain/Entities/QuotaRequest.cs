using CleanArchCqrs.Domain.Common;
using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Domain.Entities;

/// <summary>
/// Yêu cầu tăng quota lưu trữ do người dùng gửi, chờ cấp trên (ApproverId) duyệt.
/// Khác với <see cref="QuotaReservation"/> (dùng cho idempotent upload reservation).
/// </summary>
public class QuotaRequest : BaseEntity
{
    public Guid RequesterId { get; set; }
    public User Requester { get; set; } = null!;

    // Snapshot người duyệt chính lúc tạo theo cơ cấu tổ chức (Trưởng phòng / Tenant admin); người duyệt thực tế do routing quyết định
    public Guid ApproverId { get; set; }
    public User Approver { get; set; } = null!;

    public string QuotaType { get; set; } = "Storage";

    public long CurrentQuotaBytes { get; set; }
    public long RequestedAdditionalBytes { get; set; }
    public long? ApprovedAdditionalBytes { get; set; }

    public bool IsTemporary { get; set; }
    public DateTime? ExpiresAt { get; set; }

    public string Reason { get; set; } = string.Empty;

    public QuotaRequestStatus Status { get; set; } = QuotaRequestStatus.Pending;

    public DateTime? DecidedAt { get; set; }
    public Guid? DecidedByUserId { get; set; }
    public User? DecidedByUser { get; set; }
    public string? RejectionReason { get; set; }

    // Optimistic concurrency cho duyệt đồng thời (T-19, BR-05)
    public byte[]? RowVersion { get; set; }

    // T-28: thời điểm nhắc gần nhất (nhắc Pending quá hạn) — chặn nhắc lặp quá tần suất cấu hình.
    public DateTime? LastReminderSentAt { get; set; }

    // T-29: đã leo thang do quá hạn xử lý (mốc M=7 ngày) hay chưa — chặn leo thang lần 2 ở cùng mốc.
    public bool EscalatedForOverdue { get; set; }

    // Final review I-2 (BR-01 chống race): = BuildPendingUniquenessKey(RequesterId, QuotaType) khi Status ==
    // Pending, null ngay khi rời Pending. UNIQUE INDEX trên cột này (MySQL cho phép nhiều NULL) đảm bảo mỗi
    // requester chỉ có tối đa 1 request Pending cho mỗi loại quota, kể cả khi 2 request được tạo đồng thời.
    public string? PendingUniquenessKey { get; set; }

    public static string BuildPendingUniquenessKey(Guid requesterId, string quotaType)
        => $"{requesterId:D}|{quotaType}";
}
