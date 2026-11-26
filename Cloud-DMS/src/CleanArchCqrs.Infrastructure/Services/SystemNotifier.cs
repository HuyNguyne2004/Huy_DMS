using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Hubs;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Infrastructure.Services;

/// <summary>
/// Implementation của <see cref="ISystemNotifier"/>. Tạo Notification InApp cho mỗi người nhận,
/// SaveChanges một lần, sau đó gửi email và bắn SignalR best-effort.
/// </summary>
public class SystemNotifier : ISystemNotifier
{
    private readonly IApplicationDbContext _context;
    private readonly IEmailService _emailService;
    private readonly IHubContext<NotificationHub>? _hubContext;
    private readonly ILogger<SystemNotifier> _logger;

    public SystemNotifier(
        IApplicationDbContext context,
        IEmailService emailService,
        ILogger<SystemNotifier> logger)
        : this(context, emailService, null, logger)
    {
    }

    public SystemNotifier(
        IApplicationDbContext context,
        IEmailService emailService,
        IHubContext<NotificationHub>? hubContext,
        ILogger<SystemNotifier> logger)
    {
        _context = context;
        _emailService = emailService;
        _hubContext = hubContext;
        _logger = logger;
    }

    public async Task NotifyAsync(
        IReadOnlyCollection<User> recipients,
        string title,
        string content,
        NotificationType type,
        CancellationToken ct = default)
    {
        if (recipients.Count == 0)
            return;

        var notifications = new List<Notification>();

        // Tạo một Notification InApp cho mỗi người nhận.
        foreach (var recipient in recipients)
        {
            var notif = new Notification
            {
                Id = Guid.NewGuid(),
                RecipientUserId = recipient.Id,
                Channel = NotificationChannel.InApp,
                Type = type,
                Title = title,
                Content = content,
                IsRead = false,
                CreatedAt = DateTime.UtcNow
            };
            notifications.Add(notif);
            await _context.Notifications.AddAsync(notif, ct);
        }

        // Lưu tất cả trong một lần.
        await _context.SaveChangesAsync(ct);

        // Bắn SignalR realtime best-effort cho người nhận
        foreach (var notif in notifications)
        {
            try
            {
                await _hubContext.Clients.User(notif.RecipientUserId.ToString())
                    .SendAsync("ReceiveNotification", new
                    {
                        id = notif.Id,
                        title = notif.Title,
                        content = notif.Content,
                        type = notif.Type.ToString(),
                        createdAt = notif.CreatedAt
                    }, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[SignalR] Không thể gửi thông báo thời gian thực tới user {UserId}.", notif.RecipientUserId);
            }
        }

        // Gửi email best-effort — lỗi chỉ ghi log, không ném ra ngoài.
        foreach (var recipient in recipients)
        {
            try
            {
                await _emailService.SendSystemNotificationAsync(
                    recipient.Email,
                    recipient.FullName,
                    title,
                    content,
                    ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Không thể gửi email thông báo hệ thống tới {Email}.", recipient.Email);
            }
        }
    }
}
