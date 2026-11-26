namespace CleanArchCqrs.Application.Features.Notifications.DTOs;

public record NotificationDto(
    Guid Id,
    string Title,
    string Content,
    string Type,
    bool IsRead,
    DateTime CreatedAt,
    DateTime? ReadAt);
