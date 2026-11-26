using CleanArchCqrs.Domain.Common;

namespace CleanArchCqrs.Domain.Entities;

public sealed class ArchiveMember : BaseEntity
{
    public Guid TenantId { get; set; }
    public Guid PackageFileId { get; set; }
    public long DocumentVersion { get; set; } = 1;
    public string Path { get; set; } = string.Empty;
    public string ParentPath { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool IsDirectory { get; set; }
    public long SizeBytes { get; set; }
}
