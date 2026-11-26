using CleanArchCqrs.Domain.Common;

namespace CleanArchCqrs.Domain.Entities;

/// <summary>
/// Represents an enterprise tenant (organization / company).
/// </summary>
public class Tenant : BaseEntity
{
    public string Name { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty; // Unique tenant identifier (e.g., FPT, VNG)
    public string? Description { get; set; }
    public long StorageQuotaBytes { get; set; } = 10L * 1024 * 1024 * 1024; // Default 10 GB
    public long StorageUsedBytes { get; set; }
    public bool IsActive { get; set; } = true;

    /// <summary>
    /// T-45: feature flag theo tenant cho luồng yêu cầu/duyệt tăng quota (QuotaRequestsController). Mặc
    /// định tắt (false) cho MỌI tenant (cũ và mới) — admin (SystemAdmin) bật tay từng tenant qua
    /// PUT /api/admin/tenants/{tenantId}/quota-request-feature. KHÔNG ảnh hưởng các API quota cũ (xem
    /// quota, Allocate*) — những API đó không thuộc feature này.
    /// </summary>
    public bool QuotaRequestFeatureEnabled { get; set; } = true;

    /// <summary>Cho phép tải xuống file lớn chưa được quét virus. Mặc định true.</summary>
    public bool AllowUnscannedLargeFileDownload { get; set; } = true;

    /// <summary>
    /// Đánh dấu tổ chức đang trong chế độ tiếp quản lâm thời bởi SystemAdmin (khuyết TenantAdmin).
    /// </summary>
    public bool IsInterimManaged { get; set; } = false;

    /// <summary>
    /// ID của TenantAdmin cũ bị offboard trong giai đoạn Tenant khuyết Admin; null khi không khuyết.
    /// Dùng để tra cứu hồ sơ cựu Quản trị viên và hỗ trợ tái bổ nhiệm.
    /// </summary>
    public Guid? VacantAdminUserId { get; set; }

    /// <summary>
    /// ID của SystemAdmin đang tạm quyền điều hành tổ chức trong giai đoạn tiếp quản lâm thời.
    /// </summary>
    public Guid? InterimManagedByUserId { get; set; }

    /// <summary>
    /// Thời điểm bắt đầu chế độ tiếp quản lâm thời.
    /// </summary>
    public DateTime? InterimStartedAt { get; set; }

    // Navigation properties
    public ICollection<Department> Departments { get; set; } = new List<Department>();
    public ICollection<User> Users { get; set; } = new List<User>();
    public ICollection<FileEntry> Files { get; set; } = new List<FileEntry>();

    public Tenant() { }

    public Tenant(Guid id, string name, string code, long storageQuotaBytes) : base(id)
    {
        Name = name;
        Code = code;
        StorageQuotaBytes = storageQuotaBytes;
        IsActive = true;
    }
}
