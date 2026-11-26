using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;

namespace CleanArchCqrs.Application.Features.Quota.Allocation;

/// <summary>
/// Chọn phần quota phù hợp để upload và kiểm tra trạng thái khoá.
/// </summary>
public interface IQuotaPlacementService
{
    /// <summary>
    /// Chọn phần quota đầu tiên FIFO có đủ chỗ và provider đang hoạt động.
    /// Ném <see cref="Files.Commands.UploadFile.UploadQuotaExceededException"/> với thông báo:
    ///   "Đã vượt hạn mức lưu trữ, không thể tải lên."  khi IsLocked ở bất kỳ cấp nào,
    ///   "Không còn phần dung lượng nào đủ chỗ cho tệp này."  khi PickForUpload trả null.
    /// </summary>
    Task<QuotaAllocation> PickAsync(DriveRef drive, long sizeBytes, CancellationToken ct);

    /// <summary>
    /// true khi ở bất kỳ cấp nào (chủ Drive, Department, Tenant) có UsedBytes >= QuotaBytes.
    /// </summary>
    Task<bool> IsUploadLockedAsync(DriveRef drive, CancellationToken ct);

    /// <summary>
    /// Dung lượng tối đa (bytes) người dùng có thể tải lên ngay bây giờ.
    /// 0 nếu bất kỳ cấp nào đã khoá. Không xét dung lượng thật của provider (spec 2.6).
    /// </summary>
    Task<long> GetUploadableBytesAsync(DriveRef drive, CancellationToken ct);
}
