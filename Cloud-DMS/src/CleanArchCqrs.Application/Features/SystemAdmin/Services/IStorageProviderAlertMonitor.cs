namespace CleanArchCqrs.Application.Features.SystemAdmin.Services;

/// <summary>
/// Đánh giá lại trạng thái cảnh báo dung lượng cho một tài khoản lưu trữ:
/// <list type="bullet">
///   <item>Short: RealFreeBytes &lt; tổng phần hạn mức đã cấp nhưng chưa dùng.</item>
///   <item>Full: chỉ xử lý kết thúc — có notice ProviderFull và RealFreeBytes ≥ 1 GiB → xoá + gửi Recovered.</item>
/// </list>
/// </summary>
public interface IStorageProviderAlertMonitor
{
    /// <summary>
    /// Đánh giá lại trạng thái Short/Full của provider sau khi quota thay đổi hoặc dung lượng được giải phóng.
    /// </summary>
    Task ReevaluateAsync(Guid providerId, CancellationToken ct = default);

    /// <summary>
    /// Báo cáo provider đang đầy (upload thất bại do không còn chỗ). Gửi thông báo ProviderFull nếu chưa có.
    /// </summary>
    Task ReportFullAsync(Guid providerId, CancellationToken ct = default);
}
