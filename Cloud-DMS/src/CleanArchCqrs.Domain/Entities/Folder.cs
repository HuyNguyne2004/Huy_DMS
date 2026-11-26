using CleanArchCqrs.Domain.Common;
using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Domain.Entities;

public class Folder : BaseEntity
{
    public long AuthorizationVersion { get; set; } = 1;

    public Guid TenantId { get; set; }

    public Guid? ParentFolderId { get; set; }

    public string Name { get; set; } = string.Empty;

    public Guid? DepartmentId { get; set; }
    public Guid? OwnerId { get; set; }

    // --- Drive fields ---
    /// <summary>Loại drive mà thư mục thuộc về.</summary>
    public DriveKind DriveKind { get; set; }

    /// <summary>ID chủ sở hữu drive (người dùng hoặc phòng ban).</summary>
    public Guid DriveOwnerId { get; set; }

    /// <summary>Thư mục đang chờ bàn giao; khi true, toàn bộ cây con trở nên read-only với người dùng.</summary>
    public bool IsPendingHandover { get; set; }

    // --- Soft-delete / trash fields ---
    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }
    public Guid? DeletedByUserId { get; set; }

    /// <summary>
    /// Nếu thư mục này bị xóa cùng với một thư mục cha, lưu ID thư mục cha đó.
    /// </summary>
    public Guid? TrashedWithFolderId { get; set; }

    public Tenant Tenant { get; set; } = null!;

    public Department? Department { get; set; }
    public User? Owner { get; set; }

    public Folder? ParentFolder { get; set; }

    public ICollection<Folder> Children { get; set; } = new List<Folder>();

    public ICollection<FileEntry> Files { get; set; } = new List<FileEntry>();
}
