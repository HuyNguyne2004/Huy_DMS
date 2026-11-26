namespace CleanArchCqrs.Application.Common.Interfaces;

/// <summary>
/// Phát hiện lỗi giới hạn từ nhà cung cấp lưu trữ (Google, OneDrive).
/// </summary>
public interface IProviderLimitDetector
{
    /// <summary>
    /// Kiểm tra xem exception có phải lỗi giới hạn từ nhà cung cấp không.
    /// Trả về (true, retryAfter) nếu đúng, (false, null) nếu không.
    /// </summary>
    (bool IsLimit, TimeSpan? RetryAfter) TryDetect(Exception exception);
}
