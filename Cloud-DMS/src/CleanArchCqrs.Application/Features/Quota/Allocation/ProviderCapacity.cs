using CleanArchCqrs.Domain.Entities;

namespace CleanArchCqrs.Application.Features.Quota.Allocation;

/// <summary>
/// Tính dung lượng còn lại có thể cấp trên một tài khoản lưu trữ.
/// </summary>
public static class ProviderCapacity
{
    /// <summary>Dung lượng mặc định khi tài khoản chưa cấu hình TotalCapacityBytes: 15 GiB.</summary>
    public const long DefaultCapacityBytes = 15L * 1024 * 1024 * 1024;

    /// <summary>
    /// Ngưỡng để coi tài khoản đã có thể tiếp nhận thêm: còn ít nhất 1 GiB trống.
    /// </summary>
    public const long FullRecoveryThresholdBytes = 1L << 30; // 1 GiB

    /// <summary>
    /// Dung lượng còn có thể cấp cho tenant trên <paramref name="provider"/>.<br/>
    /// <c>cap = TotalCapacityBytes &gt; 0 ? TotalCapacityBytes : DefaultCapacityBytes</c><br/>
    /// <c>result = max(0, cap − ExternalUsedBytes − grantedToTenants)</c>
    /// </summary>
    /// <param name="provider">Tài khoản lưu trữ.</param>
    /// <param name="grantedToTenants">
    /// Tổng <c>GrantedBytes</c> của tất cả <c>QuotaAllocation</c> có <c>OwnerKind == Tenant</c>
    /// trên tài khoản này — do caller tính và truyền vào.
    /// </param>
    public static long AvailableForGrant(StorageProvider provider, long grantedToTenants)
    {
        if (provider.MigrationReadOnly) return 0;
        long cap = provider.TotalCapacityBytes > 0 ? provider.TotalCapacityBytes : DefaultCapacityBytes;
        return Math.Max(0, cap - provider.ExternalUsedBytes - grantedToTenants - provider.MigrationReservedGrantBytes - provider.MigrationRetainedBytes);
    }

    /// <summary>
    /// Dung lượng thực sự còn trống trên tài khoản (chưa dùng bởi bất kỳ nguồn nào).<br/>
    /// <c>result = max(0, cap − ExternalUsedBytes − UsedCapacityBytes)</c>
    /// </summary>
    public static long RealFreeBytes(StorageProvider provider)
    {
        long cap = provider.TotalCapacityBytes > 0 ? provider.TotalCapacityBytes : DefaultCapacityBytes;
        return Math.Max(0, cap - provider.ExternalUsedBytes - provider.UsedCapacityBytes - provider.MigrationReservedBytes - provider.MigrationRetainedBytes);
    }

    /// <summary>
    /// Tính dung lượng đã dùng bên ngoài hệ thống từ số liệu báo cáo của nhà cung cấp.<br/>
    /// <c>result = max(0, reportedUsedBytes − systemUsedBytes)</c>
    /// </summary>
    public static long ExternalUsedFrom(long reportedUsedBytes, long systemUsedBytes)
        => Math.Max(0, reportedUsedBytes - systemUsedBytes);
}
