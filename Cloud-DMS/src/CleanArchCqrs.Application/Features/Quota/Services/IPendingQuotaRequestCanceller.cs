using CleanArchCqrs.Domain.Entities;

namespace CleanArchCqrs.Application.Features.Quota.Services;

/// <summary>
/// Tự huỷ các yêu cầu tăng quota đang Pending của một người yêu cầu khi vai trò, phòng ban hoặc trạng thái
/// hoạt động của họ thay đổi (người duyệt và nguồn cấp được tính trực tiếp theo thông tin hiện tại).
/// </summary>
public interface IPendingQuotaRequestCanceller
{
    /// <summary>
    /// Huỷ mọi request Pending của requester trong DbContext hiện tại; KHÔNG SaveChanges (caller lưu trong
    /// transaction của mình). Trả về các request vừa huỷ để caller gửi notification sau commit.
    /// </summary>
    Task<IReadOnlyList<QuotaRequest>> CancelPendingForRequesterAsync(
        Guid requesterId, string reason, Guid? actorUserId, CancellationToken ct);
}

/// <summary>Lý do tự huỷ dùng chung cho các handler.</summary>
public static class PendingQuotaCancelReasons
{
    public const string RoleChanged = "vai trò của tài khoản đã thay đổi.";
    public const string DepartmentChanged = "tài khoản đã chuyển phòng ban.";
    public const string AccountLocked = "tài khoản đã bị khoá.";
}
