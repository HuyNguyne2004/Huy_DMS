using CleanArchCqrs.Domain.Entities;

namespace CleanArchCqrs.Application.Common.Interfaces;

/// <summary>
/// T-27 (Phase 6, US-04, E-05): tạo thông báo in-app (bắt buộc) và gửi email (best-effort) cho các sự
/// kiện trong luồng yêu cầu tăng quota. Lỗi gửi email KHÔNG được ném ra ngoài (không làm hỏng giao dịch
/// chính gọi service này) — implementation phải tự catch.
/// </summary>
public interface IQuotaNotificationService
{
    Task NotifyQuotaRequestCreatedAsync(QuotaRequest request, User approver, User requester, CancellationToken cancellationToken = default);

    Task NotifyQuotaRequestApprovedAsync(QuotaRequest request, User requester, CancellationToken cancellationToken = default);

    Task NotifyQuotaRequestPartiallyApprovedAsync(QuotaRequest request, User requester, CancellationToken cancellationToken = default);

    Task NotifyQuotaRequestRejectedAsync(QuotaRequest request, User requester, CancellationToken cancellationToken = default);

    Task NotifyQuotaGrantExpiredAsync(QuotaGrant grant, User requester, CancellationToken cancellationToken = default);

    // T-28: nhắc approver về request Pending quá hạn (quá 3 ngày).
    Task NotifyQuotaRequestReminderAsync(QuotaRequest request, User approver, CancellationToken cancellationToken = default);

    // T-29/T-30: báo approver MỚI (sau leo thang) về request vừa được chuyển lên.
    Task NotifyQuotaRequestEscalatedAsync(QuotaRequest request, User newApprover, User oldApprover, CancellationToken cancellationToken = default);

    // Báo người yêu cầu: request Pending bị tự huỷ do đổi vai trò / chuyển phòng / khoá tài khoản.
    Task NotifyQuotaRequestAutoCancelledAsync(QuotaRequest request, User requester, string reason, CancellationToken cancellationToken = default);
}
