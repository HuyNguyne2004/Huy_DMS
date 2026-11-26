using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Application.Features.Quota.Locking;

/// <summary>
/// Tham chiếu đến chủ sở hữu quota cần được kiểm tra khoá.
/// </summary>
public sealed record QuotaOwnerRef(QuotaOwnerKind Kind, Guid OwnerId);

/// <summary>
/// Yêu cầu đánh giá lại trạng thái khoá/mở khoá.
/// </summary>
/// <param name="TenantId">Tenant cần quét.</param>
/// <param name="DepartmentId">Phạm vi phòng ban cho bước khoá thực tế (null = toàn Tenant).</param>
/// <param name="NewLockCandidates">Danh sách chủ quota cần kiểm tra khoá theo tổng.</param>
/// <param name="AllowNewEffectiveLocks">Có cho phép tạo khoá thực tế mới không.</param>
/// <param name="LockNoticePrefix">Tiền tố tuỳ chọn thêm vào nội dung thông báo khoá.</param>
public sealed record LockReevaluation(
    Guid TenantId,
    Guid? DepartmentId,
    IReadOnlyList<QuotaOwnerRef> NewLockCandidates,
    bool AllowNewEffectiveLocks,
    string? LockNoticePrefix = null);

/// <summary>
/// Kết quả đánh giá lại khoá/mở khoá.
/// </summary>
/// <param name="LockNotifiedUserIds">Tập user ID đã được gửi thông báo khoá trong lần gọi này.</param>
public sealed record LockReevaluationResult(IReadOnlySet<Guid> LockNotifiedUserIds);

/// <summary>
/// Đánh giá lại trạng thái khoá/mở khoá upload và gửi thông báo khi cần.
/// </summary>
public interface IQuotaLockMonitor
{
    /// <summary>
    /// Gọi sau khi commit để kiểm tra:
    /// 1) Mở khoá các notice không còn điều kiện.
    /// 2) Tạo khoá theo tổng cho các ứng viên mới.
    /// 3) Tạo khoá thực tế cho các Drive không còn chỗ tải lên (nếu AllowNewEffectiveLocks).
    /// Bắt toàn bộ exception, ghi log và trả kết quả rỗng khi có lỗi.
    /// </summary>
    Task<LockReevaluationResult> ReevaluateAsync(LockReevaluation request, CancellationToken ct);
}
