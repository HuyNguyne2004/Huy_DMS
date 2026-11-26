namespace CleanArchCqrs.Application.Common.Exceptions;

/// <summary>
/// Ném ra khi nhà cung cấp lưu trữ từ chối upload do vượt giới hạn tốc độ hoặc dung lượng.
/// </summary>
public sealed class ProviderUploadLimitedException : Exception
{
    public TimeSpan? RetryAfter { get; }

    public ProviderUploadLimitedException(TimeSpan? retryAfter = null)
        : base("Nhà cung cấp lưu trữ đang tạm thời hạn chế tải lên. Vui lòng thử lại sau.")
    {
        RetryAfter = retryAfter;
    }

    public ProviderUploadLimitedException(string message, TimeSpan? retryAfter = null)
        : base(message)
    {
        RetryAfter = retryAfter;
    }
}
