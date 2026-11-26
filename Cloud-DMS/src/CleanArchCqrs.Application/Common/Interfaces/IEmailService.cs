namespace CleanArchCqrs.Application.Common.Interfaces;

public interface IEmailService
{
    Task SendTenantAdminInvitationAsync(
        string toEmail,
        string recipientName,
        string tenantName,
        string token,
        CancellationToken cancellationToken = default);

    Task SendDepartmentAdminInvitationAsync(
        string toEmail,
        string recipientName,
        string tenantName,
        string? departmentName,
        string token,
        CancellationToken cancellationToken = default);

    Task SendUserActivationEmailAsync(
        string toEmail,
        string recipientName,
        string token,
        CancellationToken cancellationToken = default);

    // T-27: email thông báo cho luồng yêu cầu tăng quota (US-04).
    Task SendQuotaRequestCreatedAsync(
        string toEmail,
        string recipientName,
        string requesterName,
        long requestedAdditionalBytes,
        string reason,
        CancellationToken cancellationToken = default);

    Task SendQuotaRequestApprovedAsync(
        string toEmail,
        string recipientName,
        long approvedAdditionalBytes,
        CancellationToken cancellationToken = default);

    Task SendQuotaRequestPartiallyApprovedAsync(
        string toEmail,
        string recipientName,
        long requestedAdditionalBytes,
        long approvedAdditionalBytes,
        CancellationToken cancellationToken = default);

    Task SendQuotaRequestRejectedAsync(
        string toEmail,
        string recipientName,
        string rejectionReason,
        CancellationToken cancellationToken = default);

    Task SendQuotaRequestAutoCancelledAsync(
        string toEmail,
        string recipientName,
        string reason,
        CancellationToken cancellationToken = default);

    Task SendQuotaGrantExpiredAsync(
        string toEmail,
        string recipientName,
        long expiredBytes,
        CancellationToken cancellationToken = default);

    // T-28: email nhắc approver về request Pending quá hạn.
    Task SendQuotaRequestReminderAsync(
        string toEmail,
        string recipientName,
        long requestedAdditionalBytes,
        CancellationToken cancellationToken = default);

    // T-7: email thông báo hệ thống (khoá/mở khoá quota, cảnh báo provider, v.v.).
    Task SendSystemNotificationAsync(
        string toEmail,
        string recipientName,
        string title,
        string content,
        CancellationToken cancellationToken = default);

    // T-29/T-30: email báo approver MỚI về request vừa được leo thang lên cho mình xử lý.
    Task SendQuotaRequestEscalatedAsync(
        string toEmail,
        string recipientName,
        long requestedAdditionalBytes,
        string oldApproverName,
        CancellationToken cancellationToken = default);

    // Vòng đời tệp tin: gửi cảnh báo tệp sắp hết hạn lưu trữ để người dùng chủ động sao lưu hoặc gia hạn.
    Task SendExpiringFilesWarningAsync(
        string toEmail,
        string recipientName,
        string fileName,
        DateTimeOffset expiresAt,
        int daysRemaining,
        CancellationToken cancellationToken = default);

    // Vòng đời tệp tin: gửi thông báo tệp đã chạm mốc hết hạn và đã được xóa vĩnh viễn.
    Task SendFileExpiredPurgedNotificationAsync(
        string toEmail,
        string recipientName,
        string fileName,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken = default);
}
