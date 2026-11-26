using CleanArchCqrs.Domain.Common;
using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Domain.Entities;

/// <summary>
/// Phân bổ hạn mức lưu trữ cho một chủ sở hữu (tenant, phòng ban, người dùng)
/// trên một nhà cung cấp lưu trữ cụ thể.
/// </summary>
public class QuotaAllocation : BaseEntity
{
    /// <summary>ID tenant sở hữu phân bổ này.</summary>
    public Guid TenantId { get; set; }

    /// <summary>Loại chủ sở hữu hạn mức.</summary>
    public QuotaOwnerKind OwnerKind { get; set; }

    /// <summary>ID của chủ sở hữu (tenant, phòng ban hoặc người dùng).</summary>
    public Guid OwnerId { get; set; }

    /// <summary>ID nhà cung cấp lưu trữ.</summary>
    public Guid StorageProviderId { get; set; }

    /// <summary>Navigation tới nhà cung cấp lưu trữ.</summary>
    public StorageProvider StorageProvider { get; set; } = null!;

    /// <summary>ID phân bổ cha (null nếu là phân bổ gốc cấp tenant).</summary>
    public Guid? ParentAllocationId { get; set; }

    /// <summary>Navigation tới phân bổ cha.</summary>
    public QuotaAllocation? ParentAllocation { get; set; }

    /// <summary>ID phân bổ gốc (cấp tenant) trong cây phân bổ.</summary>
    public Guid RootAllocationId { get; set; }

    /// <summary>Tổng số byte được cấp phát cho chủ sở hữu này.</summary>
    public long GrantedBytes { get; set; }

    /// <summary>Số byte đã phân bổ xuống các con.</summary>
    public long AllocatedToChildrenBytes { get; set; }

    /// <summary>Số byte đã sử dụng thực tế.</summary>
    public long UsedBytes { get; set; }

    /// <summary>
    /// Token đồng thời; chỉ service phân bổ tăng giá trị này.
    /// </summary>
    public long Version { get; set; }
}
