using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;

namespace CleanArchCqrs.Application.Features.Quota.Allocation;

/// <summary>
/// Chuyển quota sang tài khoản lưu trữ khác khi tài khoản hiện tại hết chỗ (spec 2.4).
/// </summary>
public interface IQuotaRehomeService
{
    /// <summary>
    /// Thử chuyển <paramref name="sizeBytes"/> từ các phần lá của chủ Drive sang phần Department
    /// trên provider khác còn đủ chỗ.
    /// Trả về phần lá đích (đã lưu) để upload, hoặc <c>null</c> nếu không thể chuyển.
    /// </summary>
    Task<QuotaAllocation?> TryRehomeAsync(DriveRef drive, long sizeBytes, CancellationToken ct);

    /// <summary>
    /// Dung lượng tối đa có thể chuyển được (bytes), không xét dung lượng thật của provider.
    /// </summary>
    Task<long> GetRehomePotentialAsync(DriveRef drive, CancellationToken ct);
}
