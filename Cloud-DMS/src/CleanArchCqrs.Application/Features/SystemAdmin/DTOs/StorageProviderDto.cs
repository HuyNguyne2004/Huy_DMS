using CleanArchCqrs.Domain.Entities;

namespace CleanArchCqrs.Application.Features.SystemAdmin.DTOs;

public class StorageProviderDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public StorageProviderType Type { get; set; }
    public string TypeName => Type switch
    {
        StorageProviderType.GoogleDrive => "Google Drive",
        StorageProviderType.OneDrive => "OneDrive",
        StorageProviderType.Local => "Local Storage",
        _ => "Unknown"
    };

    public long TotalCapacityBytes { get; set; }
    public long UsedCapacityBytes { get; set; }
    public long MigrationReservedBytes { get; set; }
    public long MigrationReservedGrantBytes { get; set; }
    public long MigrationRetainedBytes { get; set; }
    public bool MigrationReadOnly { get; set; }
    /// <summary>Dung lượng đã dùng bên ngoài hệ thống (không qua Cloud-DMS).</summary>
    public long ExternalUsedBytes { get; set; }
    /// <summary>Dung lượng do hệ thống lưu (= UsedCapacityBytes).</summary>
    public long SystemUsedBytes { get; set; }
    /// <summary>Dung lượng còn có thể cấp cho tenant.</summary>
    public long AvailableToGrantBytes { get; set; }
    public long AvailableCapacityBytes => Math.Max(0, TotalCapacityBytes - ExternalUsedBytes - UsedCapacityBytes - MigrationReservedBytes - MigrationRetainedBytes);

    public long AllocatedToTenantsBytes { get; set; }
    public long UnallocatedCapacityBytes => Math.Max(0, AvailableCapacityBytes - AllocatedToTenantsBytes);

    public string? RootFolderId { get; set; }
    /// <summary>Tài khoản sở hữu kho trên provider (email). Null với Local/S3.</summary>
    public string? AccountEmail { get; set; }
    public bool IsActive { get; set; }
    public string Status { get; set; } = "Connected";
    public DateTime? LastSyncAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public int TenantsCount { get; set; }
}

public class StorageProviderAvailableQuotaDto
{
    public Guid ProviderId { get; set; }
    public string ProviderName { get; set; } = string.Empty;
    public StorageProviderType Type { get; set; }
    public long TotalCapacityBytes { get; set; }
    public long CloudUsedBytes { get; set; }
    public long CloudFreeBytes { get; set; }
    public long AlreadyAllocatedBytes { get; set; }
    public long AvailableToAllocateBytes { get; set; }
}
