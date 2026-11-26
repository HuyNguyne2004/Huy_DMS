using CleanArchCqrs.Domain.Common;

namespace CleanArchCqrs.Domain.Entities;

public class DepartmentSharedLink : BaseEntity
{
    public Guid TenantId { get; set; }
    public Guid DepartmentId { get; set; }
    public Guid FileEntryId { get; set; }
    public Guid? TargetFolderId { get; set; }   // null = shared to root of Kho chung
    public Guid SharedByUserId { get; set; }

    public FileEntry FileEntry { get; set; } = null!;
}
