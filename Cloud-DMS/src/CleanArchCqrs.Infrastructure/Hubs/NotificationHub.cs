using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Infrastructure.Hubs;

/// <summary>
/// Hub SignalR cho phép client đăng ký nhận thông báo thời gian thực (Real-time Notifications).
/// Tự động định danh theo UserId từ ClaimTypes.NameIdentifier trong JWT Token.
/// </summary>
[Authorize]
public class NotificationHub : Hub
{
    private readonly ILogger<NotificationHub> _logger;

    public NotificationHub(ILogger<NotificationHub> logger)
    {
        _logger = logger;
    }

    public override async Task OnConnectedAsync()
    {
        var userId = Context.UserIdentifier;
        _logger.LogInformation("[SignalR] Người dùng kết nối NotificationHub: UserId={UserId}, ConnectionId={ConnectionId}", userId, Context.ConnectionId);
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var userId = Context.UserIdentifier;
        if (exception != null)
        {
            _logger.LogWarning(exception, "[SignalR] Người dùng ngắt kết nối với lỗi: UserId={UserId}, ConnectionId={ConnectionId}", userId, Context.ConnectionId);
        }
        else
        {
            _logger.LogInformation("[SignalR] Người dùng ngắt kết nối bình thường: UserId={UserId}, ConnectionId={ConnectionId}", userId, Context.ConnectionId);
        }
        await base.OnDisconnectedAsync(exception);
    }
}
