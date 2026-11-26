using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Utils;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Hubs;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Infrastructure.Services;

/// <summary>
/// T-27 (Phase 6, US-04, E-05): implementation của <see cref="IQuotaNotificationService"/>. Mỗi method
/// LUÔN tạo một <see cref="Notification"/> kênh InApp (BR không cho tắt in-app), sau đó best-effort gửi
/// email tương ứng qua <see cref="IEmailService"/> và đẩy SignalR realtime — lỗi SMTP/SignalR bị catch và log, KHÔNG ném ra ngoài, để
/// không làm hỏng giao dịch/luồng nghiệp vụ đã gọi service này (cùng pattern với CreateTenantAdminCommandHandler).
/// </summary>
public class QuotaNotificationService : IQuotaNotificationService
{
    private readonly IApplicationDbContext _context;
    private readonly IEmailService _emailService;
    private readonly IHubContext<NotificationHub>? _hubContext;
    private readonly ILogger<QuotaNotificationService> _logger;

    public QuotaNotificationService(
        IApplicationDbContext context,
        IEmailService emailService,
        ILogger<QuotaNotificationService> logger)
        : this(context, emailService, null, logger)
    {
    }

    public QuotaNotificationService(
        IApplicationDbContext context,
        IEmailService emailService,
        IHubContext<NotificationHub>? hubContext,
        ILogger<QuotaNotificationService> logger)
    {
        _context = context;
        _emailService = emailService;
        _hubContext = hubContext;
        _logger = logger;
    }

    public async Task NotifyQuotaRequestCreatedAsync(
        QuotaRequest request,
        User approver,
        User requester,
        CancellationToken cancellationToken = default)
    {
        var requesterName = requester.FullName;
        var formattedBytes = ByteFormatter.Format(request.RequestedAdditionalBytes);

        var title = "Có yêu cầu tăng quota lưu trữ mới cần duyệt";
        var content = $"{requesterName} vừa gửi yêu cầu tăng thêm {formattedBytes} dung lượng lưu trữ. Lý do: {request.Reason}";

        await CreateInAppNotificationAsync(approver.Id, title, content, request.Id, cancellationToken);

        try
        {
            await _emailService.SendQuotaRequestCreatedAsync(
                approver.Email,
                approver.FullName,
                requesterName,
                request.RequestedAdditionalBytes,
                request.Reason,
                cancellationToken);
        }
        catch (Exception ex)
        {
            // Không làm gián đoạn luồng tạo yêu cầu quota nếu SMTP gặp sự cố (T-27).
            _logger.LogWarning(ex, "Failed to send quota-request-created email to {Email}.", approver.Email);
        }
    }

    public async Task NotifyQuotaRequestApprovedAsync(
        QuotaRequest request,
        User requester,
        CancellationToken cancellationToken = default)
    {
        var formattedBytes = ByteFormatter.Format(request.ApprovedAdditionalBytes ?? 0);

        var title = "Yêu cầu tăng quota lưu trữ đã được duyệt";
        var content = $"Yêu cầu tăng quota lưu trữ của bạn đã được duyệt đủ thêm {formattedBytes}.";

        await CreateInAppNotificationAsync(requester.Id, title, content, request.Id, cancellationToken);

        try
        {
            await _emailService.SendQuotaRequestApprovedAsync(
                requester.Email,
                requester.FullName,
                request.ApprovedAdditionalBytes ?? 0,
                cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to send quota-request-approved email to {Email}.", requester.Email);
        }
    }

    public async Task NotifyQuotaRequestPartiallyApprovedAsync(
        QuotaRequest request,
        User requester,
        CancellationToken cancellationToken = default)
    {
        var formattedRequested = ByteFormatter.Format(request.RequestedAdditionalBytes);
        var formattedApproved = ByteFormatter.Format(request.ApprovedAdditionalBytes ?? 0);

        var title = "Yêu cầu tăng quota lưu trữ đã được duyệt một phần";
        var content = $"Yêu cầu tăng quota lưu trữ của bạn (yêu cầu thêm {formattedRequested}) đã được duyệt một phần: thêm {formattedApproved}.";

        await CreateInAppNotificationAsync(requester.Id, title, content, request.Id, cancellationToken);

        try
        {
            await _emailService.SendQuotaRequestPartiallyApprovedAsync(
                requester.Email,
                requester.FullName,
                request.RequestedAdditionalBytes,
                request.ApprovedAdditionalBytes ?? 0,
                cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to send quota-request-partially-approved email to {Email}.", requester.Email);
        }
    }

    public async Task NotifyQuotaRequestRejectedAsync(
        QuotaRequest request,
        User requester,
        CancellationToken cancellationToken = default)
    {
        var reason = request.RejectionReason ?? string.Empty;

        var title = "Yêu cầu tăng quota lưu trữ bị từ chối";
        var content = $"Yêu cầu tăng quota lưu trữ của bạn đã bị từ chối. Lý do: {reason}";

        await CreateInAppNotificationAsync(requester.Id, title, content, request.Id, cancellationToken);

        try
        {
            await _emailService.SendQuotaRequestRejectedAsync(
                requester.Email,
                requester.FullName,
                reason,
                cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to send quota-request-rejected email to {Email}.", requester.Email);
        }
    }

    public async Task NotifyQuotaRequestAutoCancelledAsync(
        QuotaRequest request,
        User requester,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var title = "Yêu cầu tăng quota đã tự động huỷ";
        var content = $"Yêu cầu tăng quota lưu trữ đang chờ duyệt của bạn đã được hệ thống tự động huỷ. Lý do: {reason}";

        await CreateInAppNotificationAsync(requester.Id, title, content, request.Id, cancellationToken);

        try
        {
            await _emailService.SendQuotaRequestAutoCancelledAsync(
                requester.Email,
                requester.FullName,
                reason,
                cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to send quota-request-auto-cancelled email to {Email}.", requester.Email);
        }
    }

    public async Task NotifyQuotaGrantExpiredAsync(
        QuotaGrant grant,
        User requester,
        CancellationToken cancellationToken = default)
    {
        var formattedBytes = ByteFormatter.Format(grant.GrantedBytes);

        var title = "Quota lưu trữ tạm thời đã hết hạn";
        var content = $"Phần quota lưu trữ tạm thời {formattedBytes} đã hết hạn và được hệ thống thu hồi.";

        await CreateInAppNotificationAsync(requester.Id, title, content, grant.QuotaRequestId, cancellationToken);

        try
        {
            await _emailService.SendQuotaGrantExpiredAsync(
                requester.Email,
                requester.FullName,
                grant.GrantedBytes,
                cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to send quota-grant-expired email to {Email}.", requester.Email);
        }
    }

    public async Task NotifyQuotaRequestReminderAsync(
        QuotaRequest request,
        User approver,
        CancellationToken cancellationToken = default)
    {
        var title = "Nhắc duyệt yêu cầu tăng quota lưu trữ";
        var content = "Bạn có 1 yêu cầu tăng quota đang chờ xử lý quá 3 ngày.";

        await CreateInAppNotificationAsync(approver.Id, title, content, request.Id, cancellationToken);

        try
        {
            await _emailService.SendQuotaRequestReminderAsync(
                approver.Email,
                approver.FullName,
                request.RequestedAdditionalBytes,
                cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to send quota-request-reminder email to {Email}.", approver.Email);
        }
    }

    public async Task NotifyQuotaRequestEscalatedAsync(
        QuotaRequest request,
        User newApprover,
        User oldApprover,
        CancellationToken cancellationToken = default)
    {
        var title = "Một yêu cầu tăng quota đã được leo thang lên cho bạn xử lý";
        var content = $"Yêu cầu tăng quota lưu trữ (trước đó do {oldApprover.FullName} xử lý) đã được leo thang lên cho bạn.";

        await CreateInAppNotificationAsync(newApprover.Id, title, content, request.Id, cancellationToken);

        try
        {
            await _emailService.SendQuotaRequestEscalatedAsync(
                newApprover.Email,
                newApprover.FullName,
                request.RequestedAdditionalBytes,
                oldApprover.FullName,
                cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to send quota-request-escalated email to {Email}.", newApprover.Email);
        }
    }

    private async Task CreateInAppNotificationAsync(
        Guid recipientUserId,
        string title,
        string content,
        Guid relatedQuotaRequestId,
        CancellationToken cancellationToken)
    {
        var notif = new Notification
        {
            Id = Guid.NewGuid(),
            RecipientUserId = recipientUserId,
            Channel = NotificationChannel.InApp,
            Type = NotificationType.QuotaRequest,
            Title = title,
            Content = content,
            IsRead = false,
            CreatedAt = DateTime.UtcNow,
            RelatedQuotaRequestId = relatedQuotaRequestId
        };

        await _context.Notifications.AddAsync(notif, cancellationToken);
        await _context.SaveChangesAsync(cancellationToken);

        // Bắn SignalR realtime best-effort
        try
        {
            await _hubContext.Clients.User(recipientUserId.ToString())
                .SendAsync("ReceiveNotification", new
                {
                    id = notif.Id,
                    title = notif.Title,
                    content = notif.Content,
                    type = notif.Type.ToString(),
                    createdAt = notif.CreatedAt
                }, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[SignalR] Không thể gửi thông báo Quota realtime tới user {UserId}.", recipientUserId);
        }
    }
}
