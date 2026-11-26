using CleanArchCqrs.Domain.Common;
using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Domain.Entities;

/// <summary>
/// Ánh xạ giữa một nút logic trong hệ thống và ID thư mục thực tế trên nhà cung cấp lưu trữ.
/// </summary>
public class ExternalFolder : BaseEntity
{
    /// <summary>ID tenant.</summary>
    public Guid TenantId { get; set; }

    /// <summary>ID nhà cung cấp lưu trữ.</summary>
    public Guid StorageProviderId { get; set; }

    /// <summary>Loại nút trong cây thư mục.</summary>
    public ExternalFolderNodeKind NodeKind { get; set; }

    /// <summary>ID của nút (tenant, phòng ban, người dùng, hoặc thư mục nội bộ).</summary>
    public Guid NodeId { get; set; }

    /// <summary>ID thư mục thực tế trên nhà cung cấp lưu trữ (ví dụ: Google Drive folder id).</summary>
    public string ExternalFolderId { get; set; } = string.Empty;
}
