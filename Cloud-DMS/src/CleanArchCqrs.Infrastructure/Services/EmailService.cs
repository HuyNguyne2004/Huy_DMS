using System.Net;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Utils;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using MimeKit;

namespace CleanArchCqrs.Infrastructure.Services;

public class EmailService : IEmailService
{
    private readonly IConfiguration _config;
    private readonly ILogger<EmailService> _logger;

    public EmailService(IConfiguration config, ILogger<EmailService> logger)
    {
        _config = config;
        _logger = logger;
    }

    // Gửi lời mời làm tenant admin
    public async Task SendTenantAdminInvitationAsync(
        string toEmail,
        string recipientName,
        string tenantName,
        string token,
        CancellationToken cancellationToken = default)
    {
        var frontendUrl = _config["EmailSettings:FrontendBaseUrl"] ?? "http://localhost:5173";
        var activationLink = $"{frontendUrl.TrimEnd('/')}/accept-invitation?token={Uri.EscapeDataString(token)}&email={Uri.EscapeDataString(toEmail)}";

        // Ghi log bảo mật: Tuyệt đối KHÔNG in activation link hoặc token ra log (BUG-29)
        _logger.LogInformation("[TENANT ADMIN INVITATION] Invitation prepared for Recipient: {Email}, Tenant: {Tenant}", toEmail, tenantName);

        var safeRecipientName = WebUtility.HtmlEncode(recipientName);
        var safeTenantName = WebUtility.HtmlEncode(tenantName);

        var subject = $"[Cloud-DMS] Lời mời làm Quản trị viên (Tenant Admin) cho tổ chức {safeTenantName}";
        var bodyHtml = $@"
        <div style='font-family: Arial, -apple-system, BlinkMacSystemFont, ""Segoe UI"", Roboto, Helvetica, sans-serif; max-width: 600px; margin: 0 auto; padding: 28px; border: 1px solid #e2e8f0; border-radius: 12px; background-color: #ffffff;'>
            <div style='text-align: center; margin-bottom: 24px;'>
                <div style='display: inline-block; background-color: #eff6ff; padding: 12px; border-radius: 12px; margin-bottom: 12px;'>
                    <span style='font-size: 28px;'>🏢</span>
                </div>
                <h1 style='color: #1e40af; margin: 0; font-size: 24px; font-weight: 700;'>Cloud-DMS Enterprise</h1>
                <p style='color: #64748b; font-size: 14px; margin-top: 4px;'>Hệ thống Quản lý Tài liệu Đa Nền tảng Đám mây</p>
            </div>
            
            <hr style='border: none; border-top: 1px solid #f1f5f9; margin: 20px 0;' />
            
            <p style='font-size: 16px; color: #1e293b; line-height: 1.5;'>
                Kính gửi <strong>{safeRecipientName}</strong>,
            </p>
            <p style='font-size: 14px; color: #475569; line-height: 1.6;'>
                Bạn vừa được Quản trị viên Hệ thống (System Admin) chỉ định làm <strong>Quản trị viên (Tenant Admin)</strong> cho tổ chức:
            </p>
            
            <div style='background-color: #f8fafc; border-left: 4px solid #3b82f6; padding: 14px 18px; border-radius: 4px; margin: 18px 0;'>
                <p style='margin: 0; font-size: 15px; font-weight: bold; color: #1e3a8a;'>{safeTenantName}</p>
                <p style='margin: 4px 0 0 0; font-size: 13px; color: #64748b;'>Vai trò: Quản trị viên Tổ chức (Tenant Administrator)</p>
            </div>

            <p style='font-size: 14px; color: #475569; line-height: 1.6;'>
                Để hoàn tất kích hoạt tài khoản và truy cập cổng quản trị, bạn chỉ cần xác nhận tài khoản bằng Gmail này hoặc nhấn vào nút bên dưới:
            </p>
            
            <div style='text-align: center; margin: 32px 0;'>
                <a href='{activationLink}' style='background-color: #2563eb; color: #ffffff; padding: 14px 32px; text-decoration: none; border-radius: 8px; font-weight: 600; font-size: 15px; display: inline-block; box-shadow: 0 4px 6px -1px rgba(37, 99, 235, 0.2);'>
                    👉 Kích hoạt Tài khoản bằng Gmail
                </a>
            </div>

            <p style='font-size: 13px; color: #0284c7; background-color: #f0f9ff; padding: 12px; border-radius: 6px; text-align: center; margin: 16px 0;'>
                💡 <strong>Đăng nhập tiện lợi:</strong> Sau khi kích hoạt, bạn có thể bấm trực tiếp <em>""Đăng nhập với Google Workspace""</em> bằng chính địa chỉ email này mà không cần ghi nhớ mật khẩu!
            </p>

            <p style='font-size: 12px; color: #94a3b8; line-height: 1.5;'>
                * Lưu ý: Liên kết này có thời hạn trong <strong>48 giờ</strong>. Nếu bạn không bấm được vào nút trên, hãy sao chép đường dẫn sau vào trình duyệt:<br/>
                <a href='{activationLink}' style='color: #2563eb; word-break: break-all;'>{activationLink}</a>
            </p>

            <hr style='border: none; border-top: 1px solid #f1f5f9; margin: 24px 0 16px 0;' />
            
            <p style='font-size: 11px; color: #94a3b8; text-align: center; margin: 0;'>
                Email này được gửi tự động từ hệ thống Cloud-DMS. Vui lòng không trả lời trực tiếp email này.<br/>
                © 2026 Cloud-DMS Team. All rights reserved.
            </p>
        </div>";

        await SendEmailInternalAsync(toEmail, recipientName, subject, bodyHtml, cancellationToken);
    }

    // Gửi lời mời làm department admin
    public async Task SendDepartmentAdminInvitationAsync(
        string toEmail,
        string recipientName,
        string tenantName,
        string? departmentName,
        string token,
        CancellationToken cancellationToken = default)
    {
        var frontendUrl = _config["EmailSettings:FrontendBaseUrl"] ?? "http://localhost:5173";
        var activationLink = $"{frontendUrl.TrimEnd('/')}/accept-invitation?token={Uri.EscapeDataString(token)}&email={Uri.EscapeDataString(toEmail)}";

        // Ghi log an toàn (BUG-29)
        _logger.LogInformation("[DEPARTMENT ADMIN INVITATION] Invitation prepared for Recipient: {Email}, Tenant: {Tenant}, Dept: {Dept}", 
            toEmail, tenantName, departmentName ?? "Chờ thiết lập");

        var safeRecipientName = WebUtility.HtmlEncode(recipientName);
        var safeTenantName = WebUtility.HtmlEncode(tenantName);
        var safeDepartmentName = departmentName != null ? WebUtility.HtmlEncode(departmentName) : null;

        var subject = $"[Cloud-DMS] Lời mời làm Trưởng phòng (Department Admin) - {safeTenantName}";
        var deptInfoHtml = !string.IsNullOrWhiteSpace(safeDepartmentName)
            ? $"Phòng ban: <strong>{safeDepartmentName}</strong>"
            : "Phòng ban: <em>Chờ thiết lập ban đầu sau khi đăng nhập</em>";

        var bodyHtml = $@"
        <div style='font-family: Arial, -apple-system, BlinkMacSystemFont, ""Segoe UI"", Roboto, Helvetica, sans-serif; max-width: 600px; margin: 0 auto; padding: 28px; border: 1px solid #e2e8f0; border-radius: 12px; background-color: #ffffff;'>
            <div style='text-align: center; margin-bottom: 24px;'>
                <div style='display: inline-block; background-color: #f0fdf4; padding: 12px; border-radius: 12px; margin-bottom: 12px;'>
                    <span style='font-size: 28px;'>📁</span>
                </div>
                <h1 style='color: #15803d; margin: 0; font-size: 24px; font-weight: 700;'>Cloud-DMS Enterprise</h1>
                <p style='color: #64748b; font-size: 14px; margin-top: 4px;'>Hệ thống Quản lý Tài liệu Đa Nền tảng Đám mây</p>
            </div>
            
            <hr style='border: none; border-top: 1px solid #f1f5f9; margin: 20px 0;' />
            
            <p style='font-size: 16px; color: #1e293b; line-height: 1.5;'>
                Kính gửi <strong>{safeRecipientName}</strong>,
            </p>
            <p style='font-size: 14px; color: #475569; line-height: 1.6;'>
                Bạn vừa được Quản trị viên của tổ chức <strong>{safeTenantName}</strong> chỉ định làm <strong>Trưởng phòng (Department Admin)</strong>:
            </p>
            
            <div style='background-color: #f8fafc; border-left: 4px solid #16a34a; padding: 14px 18px; border-radius: 4px; margin: 18px 0;'>
                <p style='margin: 0; font-size: 15px; font-weight: bold; color: #166534;'>Tổ chức: {safeTenantName}</p>
                <p style='margin: 4px 0 0 0; font-size: 13px; color: #475569;'>{deptInfoHtml}</p>
                <p style='margin: 4px 0 0 0; font-size: 13px; color: #64748b;'>Vai trò: Quản trị viên Phòng ban (Department Administrator)</p>
            </div>

            <p style='font-size: 14px; color: #475569; line-height: 1.6;'>
                Để hoàn tất kích hoạt tài khoản và tự tạo mật khẩu đăng nhập, vui lòng nhấn vào nút bên dưới:
            </p>
            
            <div style='text-align: center; margin: 32px 0;'>
                <a href='{activationLink}' style='background-color: #16a34a; color: #ffffff; padding: 14px 32px; text-decoration: none; border-radius: 8px; font-weight: 600; font-size: 15px; display: inline-block; box-shadow: 0 4px 6px -1px rgba(22, 163, 74, 0.2);'>
                    👉 Kích hoạt Tài khoản Trưởng phòng
                </a>
            </div>

            <p style='font-size: 12px; color: #94a3b8; line-height: 1.5;'>
                * Lưu ý: Liên kết có thời hạn trong <strong>48 giờ</strong>. Nếu bạn không nhấn được vào nút trên, hãy sao chép liên kết này vào trình duyệt:<br/>
                <a href='{activationLink}' style='color: #16a34a; word-break: break-all;'>{activationLink}</a>
            </p>

            <hr style='border: none; border-top: 1px solid #f1f5f9; margin: 24px 0 16px 0;' />
            
            <p style='font-size: 11px; color: #94a3b8; text-align: center; margin: 0;'>
                Email này được gửi tự động từ hệ thống Cloud-DMS. Vui lòng không trả lời trực tiếp email này.<br/>
                © 2026 Cloud-DMS Team. All rights reserved.
            </p>
        </div>";

        await SendEmailInternalAsync(toEmail, recipientName, subject, bodyHtml, cancellationToken);
    }

    // Gửi lời mời làm user thường
    public async Task SendUserActivationEmailAsync(
        string toEmail,
        string recipientName,
        string token,
        CancellationToken cancellationToken = default)
    {
        var frontendUrl = _config["EmailSettings:FrontendBaseUrl"] ?? "http://localhost:5173";
        var activationLink = $"{frontendUrl.TrimEnd('/')}/accept-invitation?token={Uri.EscapeDataString(token)}&email={Uri.EscapeDataString(toEmail)}";

        _logger.LogInformation("[USER ACTIVATION] Invitation prepared for Recipient: {Email}", toEmail);

        var safeRecipientName = WebUtility.HtmlEncode(recipientName);

        var subject = "[Cloud-DMS] Kích hoạt tài khoản người dùng của bạn";
        var bodyHtml = $@"
        <div style='font-family: Arial, sans-serif; max-width: 600px; margin: 0 auto; padding: 24px; border: 1px solid #e2e8f0; border-radius: 8px;'>
            <h2>Xin chào {safeRecipientName},</h2>
            <p>Tài khoản của bạn trên hệ thống Cloud-DMS đã được tạo thành công.</p>
            <p>Vui lòng nhấn vào liên kết bên dưới để kích hoạt tài khoản và tạo mật khẩu:</p>
            <p><a href='{activationLink}' style='background-color: #2563eb; color: #fff; padding: 10px 20px; text-decoration: none; border-radius: 6px; display: inline-block;'>Kích hoạt tài khoản</a></p>
            <p style='font-size: 12px; color: #64748b;'>Liên kết có hiệu lực trong 48 giờ.</p>
        </div>";

        await SendEmailInternalAsync(toEmail, recipientName, subject, bodyHtml, cancellationToken);
    }

    // T-27: gửi email báo có yêu cầu tăng quota mới cho người duyệt (US-04).
    public async Task SendQuotaRequestCreatedAsync(
        string toEmail,
        string recipientName,
        string requesterName,
        long requestedAdditionalBytes,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var safeRecipientName = WebUtility.HtmlEncode(recipientName);
        var safeRequesterName = WebUtility.HtmlEncode(requesterName);
        var safeReason = WebUtility.HtmlEncode(reason);
        var formattedBytes = ByteFormatter.Format(requestedAdditionalBytes);

        _logger.LogInformation("[QUOTA REQUEST CREATED] Notify approver {Email} about request from {Requester}", toEmail, requesterName);

        var subject = "[Cloud-DMS] Có yêu cầu tăng quota lưu trữ mới cần duyệt";
        var bodyHtml = $@"
        <div style='font-family: Arial, sans-serif; max-width: 600px; margin: 0 auto; padding: 24px; border: 1px solid #e2e8f0; border-radius: 8px;'>
            <h2>Xin chào {safeRecipientName},</h2>
            <p><strong>{safeRequesterName}</strong> vừa gửi yêu cầu tăng thêm <strong>{formattedBytes}</strong> dung lượng lưu trữ.</p>
            <p>Lý do: {safeReason}</p>
            <p style='font-size: 12px; color: #64748b;'>Vui lòng đăng nhập hệ thống Cloud-DMS để duyệt yêu cầu này.</p>
        </div>";

        await SendEmailInternalAsync(toEmail, recipientName, subject, bodyHtml, cancellationToken);
    }

    // T-27: gửi email báo yêu cầu tăng quota đã được duyệt đủ.
    public async Task SendQuotaRequestApprovedAsync(
        string toEmail,
        string recipientName,
        long approvedAdditionalBytes,
        CancellationToken cancellationToken = default)
    {
        var safeRecipientName = WebUtility.HtmlEncode(recipientName);
        var formattedBytes = ByteFormatter.Format(approvedAdditionalBytes);

        _logger.LogInformation("[QUOTA REQUEST APPROVED] Notify requester {Email}", toEmail);

        var subject = "[Cloud-DMS] Yêu cầu tăng quota lưu trữ đã được duyệt";
        var bodyHtml = $@"
        <div style='font-family: Arial, sans-serif; max-width: 600px; margin: 0 auto; padding: 24px; border: 1px solid #e2e8f0; border-radius: 8px;'>
            <h2>Xin chào {safeRecipientName},</h2>
            <p>Yêu cầu tăng quota lưu trữ của bạn đã được <strong>duyệt đủ</strong> thêm <strong>{formattedBytes}</strong>.</p>
        </div>";

        await SendEmailInternalAsync(toEmail, recipientName, subject, bodyHtml, cancellationToken);
    }

    // T-27: gửi email báo yêu cầu tăng quota được duyệt một phần.
    public async Task SendQuotaRequestPartiallyApprovedAsync(
        string toEmail,
        string recipientName,
        long requestedAdditionalBytes,
        long approvedAdditionalBytes,
        CancellationToken cancellationToken = default)
    {
        var safeRecipientName = WebUtility.HtmlEncode(recipientName);
        var formattedRequested = ByteFormatter.Format(requestedAdditionalBytes);
        var formattedApproved = ByteFormatter.Format(approvedAdditionalBytes);

        _logger.LogInformation("[QUOTA REQUEST PARTIALLY APPROVED] Notify requester {Email}", toEmail);

        var subject = "[Cloud-DMS] Yêu cầu tăng quota lưu trữ đã được duyệt một phần";
        var bodyHtml = $@"
        <div style='font-family: Arial, sans-serif; max-width: 600px; margin: 0 auto; padding: 24px; border: 1px solid #e2e8f0; border-radius: 8px;'>
            <h2>Xin chào {safeRecipientName},</h2>
            <p>Yêu cầu tăng quota lưu trữ của bạn (yêu cầu thêm <strong>{formattedRequested}</strong>) đã được
            <strong>duyệt một phần</strong>: thêm <strong>{formattedApproved}</strong>.</p>
        </div>";

        await SendEmailInternalAsync(toEmail, recipientName, subject, bodyHtml, cancellationToken);
    }

    // T-27: gửi email báo yêu cầu tăng quota bị từ chối, kèm lý do (US-04).
    public async Task SendQuotaRequestRejectedAsync(
        string toEmail,
        string recipientName,
        string rejectionReason,
        CancellationToken cancellationToken = default)
    {
        var safeRecipientName = WebUtility.HtmlEncode(recipientName);
        var safeReason = WebUtility.HtmlEncode(rejectionReason);

        _logger.LogInformation("[QUOTA REQUEST REJECTED] Notify requester {Email}", toEmail);

        var subject = "[Cloud-DMS] Yêu cầu tăng quota lưu trữ bị từ chối";
        var bodyHtml = $@"
        <div style='font-family: Arial, sans-serif; max-width: 600px; margin: 0 auto; padding: 24px; border: 1px solid #e2e8f0; border-radius: 8px;'>
            <h2>Xin chào {safeRecipientName},</h2>
            <p>Rất tiếc, yêu cầu tăng quota lưu trữ của bạn đã bị <strong>từ chối</strong>.</p>
            <p>Lý do: {safeReason}</p>
        </div>";

        await SendEmailInternalAsync(toEmail, recipientName, subject, bodyHtml, cancellationToken);
    }

    // Báo yêu cầu tăng quota đang chờ duyệt đã bị hệ thống tự huỷ.
    public async Task SendQuotaRequestAutoCancelledAsync(
        string toEmail,
        string recipientName,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var safeRecipientName = WebUtility.HtmlEncode(recipientName);
        var safeReason = WebUtility.HtmlEncode(reason);

        _logger.LogInformation("[QUOTA REQUEST AUTO CANCELLED] Notify requester {Email}", toEmail);

        var subject = "[Cloud-DMS] Yêu cầu tăng quota lưu trữ đã tự động huỷ";
        var bodyHtml = $@"
        <div style='font-family: Arial, sans-serif; max-width: 600px; margin: 0 auto; padding: 24px; border: 1px solid #e2e8f0; border-radius: 8px;'>
            <h2>Xin chào {safeRecipientName},</h2>
            <p>Yêu cầu tăng quota lưu trữ đang chờ duyệt của bạn đã được hệ thống <strong>tự động huỷ</strong>.</p>
            <p>Lý do: {safeReason}</p>
        </div>";

        await SendEmailInternalAsync(toEmail, recipientName, subject, bodyHtml, cancellationToken);
    }

    // T-27: gửi email báo quota tạm thời đã hết hạn và bị thu hồi.
    public async Task SendQuotaGrantExpiredAsync(
        string toEmail,
        string recipientName,
        long expiredBytes,
        CancellationToken cancellationToken = default)
    {
        var safeRecipientName = WebUtility.HtmlEncode(recipientName);
        var formattedBytes = ByteFormatter.Format(expiredBytes);

        _logger.LogInformation("[QUOTA GRANT EXPIRED] Notify account {Email}", toEmail);

        var subject = "[Cloud-DMS] Quota lưu trữ tạm thời đã hết hạn";
        var bodyHtml = $@"
        <div style='font-family: Arial, sans-serif; max-width: 600px; margin: 0 auto; padding: 24px; border: 1px solid #e2e8f0; border-radius: 8px;'>
            <h2>Xin chào {safeRecipientName},</h2>
            <p>Phần quota lưu trữ tạm thời <strong>{formattedBytes}</strong> đã hết hạn và được hệ thống thu hồi.</p>
        </div>";

        await SendEmailInternalAsync(toEmail, recipientName, subject, bodyHtml, cancellationToken);
    }

    // T-28: gửi email nhắc approver về request Pending quá hạn.
    public async Task SendQuotaRequestReminderAsync(
        string toEmail,
        string recipientName,
        long requestedAdditionalBytes,
        CancellationToken cancellationToken = default)
    {
        var safeRecipientName = WebUtility.HtmlEncode(recipientName);
        var formattedBytes = ByteFormatter.Format(requestedAdditionalBytes);

        _logger.LogInformation("[QUOTA REQUEST REMINDER] Notify approver {Email}", toEmail);

        var subject = "[Cloud-DMS] Nhắc duyệt yêu cầu tăng quota lưu trữ";
        var bodyHtml = $@"
        <div style='font-family: Arial, sans-serif; max-width: 600px; margin: 0 auto; padding: 24px; border: 1px solid #e2e8f0; border-radius: 8px;'>
            <h2>Xin chào {safeRecipientName},</h2>
            <p>Bạn có 1 yêu cầu tăng quota lưu trữ (thêm <strong>{formattedBytes}</strong>) đang chờ xử lý quá <strong>3 ngày</strong>.</p>
            <p style='font-size: 12px; color: #64748b;'>Vui lòng đăng nhập hệ thống Cloud-DMS để xử lý yêu cầu này.</p>
        </div>";

        await SendEmailInternalAsync(toEmail, recipientName, subject, bodyHtml, cancellationToken);
    }

    // T-7: gửi email thông báo hệ thống (khoá/mở khoá quota, cảnh báo provider).
    public async Task SendSystemNotificationAsync(
        string toEmail,
        string recipientName,
        string title,
        string content,
        CancellationToken cancellationToken = default)
    {
        var safeRecipientName = System.Net.WebUtility.HtmlEncode(recipientName);
        var safeTitle = System.Net.WebUtility.HtmlEncode(title);
        var safeContent = System.Net.WebUtility.HtmlEncode(content);

        _logger.LogInformation("[SYSTEM NOTIFICATION] Send to {Email}: {Title}", toEmail, title);

        var subject = $"[Cloud-DMS] {safeTitle}";
        var bodyHtml = $@"
        <div style='font-family: Arial, sans-serif; max-width: 600px; margin: 0 auto; padding: 24px; border: 1px solid #e2e8f0; border-radius: 8px;'>
            <h2>Xin chào {safeRecipientName},</h2>
            <p>{safeContent}</p>
            <p style='font-size: 12px; color: #64748b;'>Email này được gửi tự động từ hệ thống Cloud-DMS. Vui lòng không trả lời trực tiếp email này.</p>
        </div>";

        await SendEmailInternalAsync(toEmail, recipientName, subject, bodyHtml, cancellationToken);
    }

    // T-29/T-30: gửi email báo approver MỚI về request vừa được leo thang lên cho mình.
    public async Task SendQuotaRequestEscalatedAsync(
        string toEmail,
        string recipientName,
        long requestedAdditionalBytes,
        string oldApproverName,
        CancellationToken cancellationToken = default)
    {
        var safeRecipientName = WebUtility.HtmlEncode(recipientName);
        var safeOldApproverName = WebUtility.HtmlEncode(oldApproverName);
        var formattedBytes = ByteFormatter.Format(requestedAdditionalBytes);

        _logger.LogInformation("[QUOTA REQUEST ESCALATED] Notify new approver {Email}", toEmail);

        var subject = "[Cloud-DMS] Một yêu cầu tăng quota lưu trữ đã được leo thang lên cho bạn";
        var bodyHtml = $@"
        <div style='font-family: Arial, sans-serif; max-width: 600px; margin: 0 auto; padding: 24px; border: 1px solid #e2e8f0; border-radius: 8px;'>
            <h2>Xin chào {safeRecipientName},</h2>
            <p>Một yêu cầu tăng quota lưu trữ (thêm <strong>{formattedBytes}</strong>), trước đó do <strong>{safeOldApproverName}</strong>
            xử lý, đã được leo thang lên cho bạn xử lý.</p>
            <p style='font-size: 12px; color: #64748b;'>Vui lòng đăng nhập hệ thống Cloud-DMS để xử lý yêu cầu này.</p>
        </div>";

        await SendEmailInternalAsync(toEmail, recipientName, subject, bodyHtml, cancellationToken);
    }

    // Cảnh báo tệp tin sắp hết hạn lưu trữ
    public async Task SendExpiringFilesWarningAsync(
        string toEmail,
        string recipientName,
        string fileName,
        DateTimeOffset expiresAt,
        int daysRemaining,
        CancellationToken cancellationToken = default)
    {
        var frontendUrl = _config["EmailSettings:FrontendBaseUrl"] ?? "http://localhost:3000";
        var storageLink = $"{frontendUrl.TrimEnd('/')}/storage";

        var safeRecipientName = WebUtility.HtmlEncode(recipientName);
        var safeFileName = WebUtility.HtmlEncode(fileName);
        var formattedDate = expiresAt.ToString("dd/MM/yyyy HH:mm");

        _logger.LogInformation("[RETENTION EXPIRY WARNING] Sending warning email to {Email} for file '{FileName}'", toEmail, fileName);

        var subject = $"[Cloud-DMS] Cảnh báo: Tệp tin '{safeFileName}' sắp hết hạn lưu trữ";
        var bodyHtml = $@"
        <div style='font-family: Arial, -apple-system, BlinkMacSystemFont, ""Segoe UI"", Roboto, Helvetica, sans-serif; max-width: 600px; margin: 0 auto; padding: 24px; border: 1px solid #fed7aa; border-radius: 12px; background-color: #ffffff;'>
            <div style='text-align: center; margin-bottom: 20px;'>
                <div style='display: inline-block; background-color: #fff7ed; padding: 12px; border-radius: 12px; margin-bottom: 8px;'>
                    <span style='font-size: 28px;'>⚠️</span>
                </div>
                <h2 style='color: #c2410c; margin: 0; font-size: 20px;'>Cảnh Báo Hết Hạn Lưu Trữ Tệp Tin</h2>
                <p style='color: #64748b; font-size: 13px; margin-top: 4px;'>Hệ thống Quản lý Tài liệu Cloud-DMS</p>
            </div>
            
            <p style='font-size: 15px; color: #1e293b; line-height: 1.5;'>
                Kính gửi <strong>{safeRecipientName}</strong>,
            </p>
            <p style='font-size: 14px; color: #475569; line-height: 1.6;'>
                Tệp tin do bạn tải lên trên hệ thống Cloud-DMS sắp chạm mốc hết hạn lưu trữ:
            </p>

            <div style='background-color: #fff7ed; border-left: 4px solid #f97316; padding: 14px 18px; border-radius: 4px; margin: 16px 0;'>
                <p style='margin: 0; font-size: 15px; font-weight: bold; color: #9a3412;'>📄 {safeFileName}</p>
                <p style='margin: 6px 0 0 0; font-size: 13px; color: #7c2d12;'>Mốc hết hạn: <strong>{formattedDate} UTC</strong> (khoảng {daysRemaining} ngày tới)</p>
            </div>

            <p style='font-size: 14px; color: #475569; line-height: 1.6;'>
                Theo chính sách lưu trữ, tệp tin khi đến hạn sẽ được <strong>xóa vĩnh viễn tự động</strong> khỏi Cloud Storage để thu hồi dung lượng Quota.
                Vui lòng truy cập hệ thống để <strong>tải về sao lưu máy cá nhân</strong> hoặc bấm <strong>Gia hạn lưu trữ</strong> nếu bạn cần tiếp tục sử dụng.
            </p>

            <div style='text-align: center; margin: 28px 0;'>
                <a href='{storageLink}' style='background-color: #ea580c; color: #ffffff; padding: 12px 28px; text-decoration: none; border-radius: 8px; font-weight: 600; font-size: 14px; display: inline-block; box-shadow: 0 4px 6px -1px rgba(234, 88, 12, 0.2);'>
                    👉 Xem Danh Sách Tệp Sắp Hết Hạn
                </a>
            </div>

            <hr style='border: none; border-top: 1px solid #f1f5f9; margin: 20px 0 12px 0;' />
            <p style='font-size: 11px; color: #94a3b8; text-align: center; margin: 0;'>
                Email này được gửi tự động từ hệ thống Cloud-DMS. Vui lòng không trả lời trực tiếp email này.<br/>
                © 2026 Cloud-DMS Team.
            </p>
        </div>";

        await SendEmailInternalAsync(toEmail, recipientName, subject, bodyHtml, cancellationToken);
    }

    // Thông báo tệp tin đã chạm mốc hết hạn và đã được xóa vĩnh viễn
    public async Task SendFileExpiredPurgedNotificationAsync(
        string toEmail,
        string recipientName,
        string fileName,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken = default)
    {
        var safeRecipientName = WebUtility.HtmlEncode(recipientName);
        var safeFileName = WebUtility.HtmlEncode(fileName);
        var formattedDate = expiresAt.ToString("dd/MM/yyyy HH:mm");

        _logger.LogInformation("[RETENTION PURGED NOTIFICATION] Sending purge notification email to {Email} for file '{FileName}'", toEmail, fileName);

        var subject = $"[Cloud-DMS] Thông báo: Tệp tin '{safeFileName}' đã hết hạn lưu trữ và được xóa";
        var bodyHtml = $@"
        <div style='font-family: Arial, -apple-system, BlinkMacSystemFont, ""Segoe UI"", Roboto, Helvetica, sans-serif; max-width: 600px; margin: 0 auto; padding: 24px; border: 1px solid #fecaca; border-radius: 12px; background-color: #ffffff;'>
            <div style='text-align: center; margin-bottom: 20px;'>
                <div style='display: inline-block; background-color: #fef2f2; padding: 12px; border-radius: 12px; margin-bottom: 8px;'>
                    <span style='font-size: 28px;'>🗑️</span>
                </div>
                <h2 style='color: #dc2626; margin: 0; font-size: 20px;'>Tệp Tin Đã Hết Hạn Lưu Trữ</h2>
                <p style='color: #64748b; font-size: 13px; margin-top: 4px;'>Hệ thống Quản lý Tài liệu Cloud-DMS</p>
            </div>
            
            <p style='font-size: 15px; color: #1e293b; line-height: 1.5;'>
                Kính gửi <strong>{safeRecipientName}</strong>,
            </p>
            <p style='font-size: 14px; color: #475569; line-height: 1.6;'>
                Tệp tin của bạn trên hệ thống Cloud-DMS đã chạm mốc thời hạn lưu trữ:
            </p>

            <div style='background-color: #fef2f2; border-left: 4px solid #ef4444; padding: 14px 18px; border-radius: 4px; margin: 16px 0;'>
                <p style='margin: 0; font-size: 15px; font-weight: bold; color: #991b1b;'>📄 {safeFileName}</p>
                <p style='margin: 6px 0 0 0; font-size: 13px; color: #7f1d1d;'>Thời điểm hết hạn: <strong>{formattedDate} UTC</strong></p>
            </div>

            <p style='font-size: 14px; color: #475569; line-height: 1.6;'>
                Theo chính sách quản lý vòng đời tài liệu, hệ thống đã <strong>xóa vĩnh viễn</strong> tệp tin này khỏi Cloud Storage nhằm thu hồi dung lượng Quota cho tổ chức.
            </p>

            <hr style='border: none; border-top: 1px solid #f1f5f9; margin: 20px 0 12px 0;' />
            <p style='font-size: 11px; color: #94a3b8; text-align: center; margin: 0;'>
                Email này được gửi tự động từ hệ thống Cloud-DMS. Vui lòng không trả lời trực tiếp email này.<br/>
                © 2026 Cloud-DMS Team.
            </p>
        </div>";

        await SendEmailInternalAsync(toEmail, recipientName, subject, bodyHtml, cancellationToken);
    }

    private async Task SendEmailInternalAsync(
        string toEmail,
        string recipientName,
        string subject,
        string bodyHtml,
        CancellationToken cancellationToken)
    {
        var smtpHost = _config["EmailSettings:SmtpHost"];
        var senderEmail = _config["EmailSettings:SenderEmail"]?.Trim();
        var senderPassword = _config["EmailSettings:Password"]?.Replace(" ", "").Trim();
        var senderName = _config["EmailSettings:SenderName"] ?? "Cloud-DMS System";
        var smtpPort = int.TryParse(_config["EmailSettings:SmtpPort"], out var port) ? port : 587;

        // Fallback: If not configured, don't crash, just log and return
        if (string.IsNullOrWhiteSpace(smtpHost) || string.IsNullOrWhiteSpace(senderEmail) || string.IsNullOrWhiteSpace(senderPassword) || senderPassword.Contains("your-app-password"))
        {
            _logger.LogWarning("EmailSettings not fully configured in appsettings.json. Email simulation mode: message not dispatched via SMTP.");
            return;
        }

        try
        {
            var message = new MimeMessage();
            message.From.Add(new MailboxAddress(senderName, senderEmail));
            message.To.Add(new MailboxAddress(recipientName, toEmail));
            message.Subject = subject;
            
            var bodyBuilder = new BodyBuilder { HtmlBody = bodyHtml };
            message.Body = bodyBuilder.ToMessageBody();

            using var client = new SmtpClient();
            await client.ConnectAsync(smtpHost, smtpPort, SecureSocketOptions.StartTls, cancellationToken);
            await client.AuthenticateAsync(senderEmail, senderPassword, cancellationToken);
            await client.SendAsync(message, cancellationToken);
            await client.DisconnectAsync(true, cancellationToken);

            _logger.LogInformation("Email successfully sent via SMTP to {ToEmail}", toEmail);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to deliver email via SMTP to {ToEmail}.", toEmail);
            // Re-throw so caller/system is aware of the email delivery failure (BUG-30)
            throw new InvalidOperationException($"Không thể gửi email thông báo tới {toEmail}: {ex.Message}", ex);
        }
    }
}
