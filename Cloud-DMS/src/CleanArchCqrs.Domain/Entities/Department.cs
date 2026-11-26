using CleanArchCqrs.Domain.Common;

namespace CleanArchCqrs.Domain.Entities;

/// <summary>
/// Represents a department inside an enterprise tenant (e.g., IT, HR, Accounting).
/// </summary>
public class Department : BaseEntity
{
    public Guid TenantId { get; set; }
    public Tenant Tenant { get; set; } = null!;

    public string Name { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty; // Unique code within tenant (e.g., IT, HR)
    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;

    private long _quotaBytes;
    private long _usedBytes;

    public long QuotaBytes
    {
        get => _quotaBytes;
        set => _quotaBytes = value >= 0
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), "Quota cannot be negative.");
    }

    public long UsedBytes
    {
        get => _usedBytes;
        set => _usedBytes = value >= 0
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), "Used bytes cannot be negative.");
    }

    // Compatibility aliases used by the department-admin endpoints retained from main.
    public long StorageQuotaBytes { get => QuotaBytes; set => QuotaBytes = value; }
    public long StorageUsedBytes { get => UsedBytes; set => UsedBytes = value; }

    private long _sharedQuotaBytes;
    private long _sharedUsedBytes;

    /// <summary>Hạn mức lưu trữ kho dùng chung của phòng ban (byte).</summary>
    public long SharedQuotaBytes
    {
        get => _sharedQuotaBytes;
        set => _sharedQuotaBytes = value >= 0
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), "Shared quota cannot be negative.");
    }

    /// <summary>Số byte đã sử dụng trong kho dùng chung của phòng ban.</summary>
    public long SharedUsedBytes
    {
        get => _sharedUsedBytes;
        set => _sharedUsedBytes = value >= 0
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), "Shared used bytes cannot be negative.");
    }

    /// <summary>
    /// Lưu trữ hạn mức Quota ban đầu của Trưởng phòng cũ trong giai đoạn phòng ban bị khuyết Lead (TenantAdmin tạm giữ).
    /// Được chuyển giao cho Trưởng phòng mới khi bổ nhiệm và reset về null sau khi hoàn tất.
    /// </summary>
    public long? VacantLeadQuotaBytes { get; set; }

    /// <summary>
    /// TP cũ đang được tạm giữ tài sản cá nhân khi phòng khuyết Lead; null khi không khuyết.
    /// </summary>
    public Guid? VacantLeadUserId { get; set; }

    /// <summary>
    /// ID của Thư mục Bàn giao tạm giữ trong kho của TenantAdmin.
    /// Được chuyển giao cho Trưởng phòng mới khi bổ nhiệm và reset về null sau khi hoàn tất.
    /// </summary>
    public Guid? InterimHandoverFolderId { get; set; }

    private int _retentionDays = 30;

    /// <summary>
    /// Số ngày lưu trữ tệp tin bắt buộc của phòng ban (mặc định 30, >= 1).
    /// Do chính Trưởng phòng quyết định khi khởi tạo hoặc cập nhật chính sách.
    /// </summary>
    public int RetentionDays
    {
        get => _retentionDays;
        set => _retentionDays = value > 0
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), "Số ngày lưu trữ của phòng ban phải lớn hơn 0.");
    }

    // Navigation properties
    public ICollection<User> Users { get; set; } = new List<User>();
    public ICollection<UserStorageQuota> UserStorageQuotas { get; set; } = new List<UserStorageQuota>();
    public ICollection<Folder> Folders { get; set; } = new List<Folder>();
    public ICollection<FileEntry> Files { get; set; } = new List<FileEntry>();

    public Department() { }

    public Department(Guid id, Guid tenantId, string name, string code) : base(id)
    {
        TenantId = tenantId;
        Name = name;
        Code = code;
        IsActive = true;
    }
}
