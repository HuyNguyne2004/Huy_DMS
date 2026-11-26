namespace CleanArchCqrs.Application.Features.Drive.Services;

/// <summary>
/// Kiểm tra xem thư mục (hoặc tổ tiên) có đang trong trạng thái bàn giao chưa xác nhận không.
/// </summary>
public interface IHandoverLockGuard
{
    /// <summary>
    /// Ném <see cref="CleanArchCqrs.Application.Common.Exceptions.BusinessRuleException"/> với
    /// <see cref="HandoverMessages.Locked"/> nếu <paramref name="folderId"/> hoặc một tổ tiên
    /// của nó có <c>IsPendingHandover == true</c>.
    /// <c>null</c> (gốc drive) luôn cho qua.
    /// </summary>
    Task EnsureNotLockedAsync(Guid? folderId, CancellationToken ct);
}
