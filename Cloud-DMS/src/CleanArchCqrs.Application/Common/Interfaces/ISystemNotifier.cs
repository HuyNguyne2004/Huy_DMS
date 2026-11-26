using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Application.Common.Interfaces;

/// <summary>
/// Gửi thông báo hệ thống (in-app + email best-effort) tới một danh sách người nhận.
/// </summary>
public interface ISystemNotifier
{
    /// <summary>
    /// Tạo một <see cref="Notification"/> (InApp) cho mỗi người nhận, lưu một lần duy nhất,
    /// sau đó gửi email best-effort — lỗi email chỉ ghi log, không ném ra ngoài.
    /// </summary>
    Task NotifyAsync(
        IReadOnlyCollection<User> recipients,
        string title,
        string content,
        NotificationType type,
        CancellationToken ct = default);
}
