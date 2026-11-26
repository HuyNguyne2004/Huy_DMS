namespace CleanArchCqrs.Application.Features.Quota.Allocation;

/// <summary>
/// Tính lại các bộ đếm tổng hợp (UsedBytes, SharedUsedBytes, StorageUsedBytes)
/// từ bảng QuotaAllocation. Dùng sau khi seed dữ liệu hoặc khi phát hiện lệch.
/// </summary>
public interface IQuotaAggregateRecalculator
{
    /// <summary>
    /// Đặt lại tất cả các bộ đếm tổng hợp theo giá trị thực trong bảng QuotaAllocation,
    /// rồi lưu một lần duy nhất.
    /// </summary>
    Task RecalculateAsync(CancellationToken ct = default);
}
