using CleanArchCqrs.Domain.Common;

namespace CleanArchCqrs.Domain.Entities;

public class StorageMigrationProviderLock
{
    public Guid ProviderId { get; set; }
    public Guid JobId { get; set; }
}

public class StorageMigrationJob : BaseEntity
{
    public Guid SourceProviderId { get; set; }
    public Guid DestinationProviderId { get; set; }
    public Guid RequestedBy { get; set; }
    public string RequestKey { get; set; } = "";
    public string State { get; set; } = "Draft";
    public string ResumeState { get; set; } = "Copying";
    public string SourceIdentity { get; set; } = "";
    public string DestinationIdentity { get; set; } = "";
    public string SourceConfigHash { get; set; } = "";
    public string DestinationConfigHash { get; set; } = "";
    public string InventoryHash { get; set; } = "";
    public string ProbeKey { get; set; } = "";
    public bool ProbeVerified { get; set; }
    public bool ProbeCleaned { get; set; }
    public long Revision { get; set; } = 1;
    public long TotalBytes { get; set; }
    public long GrantBytes { get; set; }
    public long ReservedBytes { get; set; }
    public long ReservedGrantBytes { get; set; }
    public string ErrorCode { get; set; } = "";
    public bool Maintenance { get; set; }
    public bool Participating { get; set; }
    public Guid? LeaseOwner { get; set; }
    public DateTimeOffset? LeaseUntil { get; set; }
    public DateTimeOffset? CleanupAfter { get; set; }
    public bool CleanupAuthorized { get; set; }
}

public class StorageMigrationTenant : BaseEntity
{
    public Guid JobId { get; set; }
    public Guid TenantId { get; set; }
    public bool CutOver { get; set; }
}

// One item per physical object. Reference rows are resolved again under the maintenance fence.
public class StorageMigrationItem : BaseEntity
{
    public Guid JobId { get; set; }
    public Guid TenantId { get; set; }
    public Guid FileId { get; set; }
    public long DocumentVersion { get; set; }
    public string SourceKey { get; set; } = "";
    public string SourceFingerprint { get; set; } = "";
    public string DestinationKey { get; set; } = "";
    public string ParentKey { get; set; } = "";
    public string ContentType { get; set; } = "application/octet-stream";
    public long SizeBytes { get; set; }
    public string Sha256 { get; set; } = "";
    public string State { get; set; } = "Pending";
    public string? ProtectedSession { get; set; }
    public long ConfirmedBytes { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset? RetryAfter { get; set; }
    public string ErrorCode { get; set; } = "";
    public bool SourceDeleted { get; set; }
    public bool IsArtifact { get; set; }
}
