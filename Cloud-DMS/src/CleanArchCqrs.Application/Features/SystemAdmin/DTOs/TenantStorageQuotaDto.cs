using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Application.Features.SystemAdmin.DTOs;

public class TenantQuotaAllocationDto
{
    public Guid AllocationId { get; set; }
    public Guid StorageProviderId { get; set; }
    public string? StorageProviderName { get; set; }
    public StorageProviderType? StorageProviderType { get; set; }
    public long GrantedBytes { get; set; }
    public long AllocatedToChildrenBytes { get; set; }
    public long UsedBytes { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class TenantStorageQuotaDto
{
    public Guid TenantId { get; set; }
    public string TenantName { get; set; } = string.Empty;
    public string TenantCode { get; set; } = string.Empty;
    public Guid? StorageProviderId { get; set; }
    public string? StorageProviderName { get; set; }
    public StorageProviderType? StorageProviderType { get; set; }

    public long StorageQuotaBytes { get; set; }
    public long StorageUsedBytes { get; set; }
    public long AllocatedToDepartmentsBytes { get; set; }

    // Các thuộc tính tính toán từ nhánh huy
    public long UnallocatedBytes { get; set; }
    public long ActualStorageUsedBytes { get; set; }
    public long AvailableBytes => UnallocatedBytes;
    public double UsagePercentage => StorageQuotaBytes > 0 
        ? Math.Round((double)AllocatedToDepartmentsBytes / StorageQuotaBytes * 100, 2) 
        : 0;

    // Danh sách các phần phân bổ hạn mức trên từng Storage Provider
    public List<TenantQuotaAllocationDto> Allocations { get; set; } = new();
}
