using CleanArchCqrs.Domain.Common;

namespace CleanArchCqrs.Domain.Entities;

public enum StorageProviderType
{
    Local = 0,
    GoogleDrive = 1,
    OneDrive = 2,
    S3 = 3
}

public class StorageProvider : BaseEntity
{
    public long MigrationReservedBytes { get; set; }
    public long MigrationReservedGrantBytes { get; set; }
    public long MigrationRetainedBytes { get; set; }
    public bool MigrationReadOnly { get; set; }
    public string Name { get; set; } = string.Empty;
    public StorageProviderType Type { get; set; }
    public string ConfigEncrypted { get; set; } = string.Empty;
    public long TotalCapacityBytes { get; set; }
    /// <summary>Dung lượng do hệ thống lưu (tệp đã upload qua Cloud-DMS).</summary>
    public long UsedCapacityBytes { get; set; }
    /// <summary>Dung lượng đã dùng bên ngoài hệ thống (không qua Cloud-DMS).</summary>
    public long ExternalUsedBytes { get; set; }
    public long StagingUsedBytes { get; set; }
    public string? RootFolderId { get; set; }
    /// <summary>
    /// Tài khoản sở hữu kho trên provider (email Google Drive / OneDrive), lấy từ provider mỗi lần
    /// đồng bộ dung lượng. Chỉ để hiển thị cho người vận hành biết Drive của ai đang đầy —
    /// KHÔNG dùng làm định danh phân quyền. Null với Local/S3 hoặc khi provider không trả về.
    /// </summary>
    [System.ComponentModel.DataAnnotations.MaxLength(320)]
    public string? AccountEmail { get; set; }
    public bool IsActive { get; set; } = true;
    public string Status { get; set; } = "Connected";
    public DateTime? LastSyncAt { get; set; }

    public ICollection<FileEntry> Files { get; set; } = new List<FileEntry>();

    public StorageProvider() { }

    public StorageProvider(string name, StorageProviderType type, string configEncrypted, long totalCapacityBytes, long usedCapacityBytes, string? rootFolderId)
    {
        Id = Guid.NewGuid();
        Name = name;
        Type = type;
        ConfigEncrypted = configEncrypted;
        TotalCapacityBytes = totalCapacityBytes;
        UsedCapacityBytes = usedCapacityBytes;
        RootFolderId = rootFolderId;
        IsActive = true;
        Status = "Connected";
        LastSyncAt = DateTime.UtcNow;
        CreatedAt = DateTime.UtcNow;
    }
}
