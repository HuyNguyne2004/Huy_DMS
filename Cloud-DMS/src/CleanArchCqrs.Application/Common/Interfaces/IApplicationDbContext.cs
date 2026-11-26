using CleanArchCqrs.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Common.Interfaces;

public interface IApplicationDbContext
{
    DbSet<StorageMigrationJob> StorageMigrationJobs { get; }
    DbSet<StorageMigrationProviderLock> StorageMigrationProviderLocks { get; }
    DbSet<StorageMigrationTenant> StorageMigrationTenants { get; }
    DbSet<StorageMigrationItem> StorageMigrationItems { get; }
    DbSet<FileContentVersion> FileContentVersions { get; }
    DbSet<ArchiveMember> ArchiveMembers { get; }
    DbSet<FileSearchGeneration> FileSearchGenerations { get; }
    DbSet<FileTextChunk> FileTextChunks { get; }
    DbSet<FilePreviewArtifact> FilePreviewArtifacts { get; }
    DbSet<DocumentOutboxMessage> DocumentOutboxMessages { get; }
    DbSet<FileUploadSession> FileUploadSessions { get; }
    DbSet<LegacyUploadIntent> LegacyUploadIntents { get; }
    DbSet<Team> Teams { get; }
    DbSet<TeamMember> TeamMembers { get; }
    DbSet<ResourceGrant> ResourceGrants { get; }

    DbSet<User> Users { get; }
    DbSet<Role> Roles { get; }
    DbSet<Permission> Permissions { get; }
    DbSet<UserRole> UserRoles { get; }
    DbSet<RolePermission> RolePermissions { get; }
    DbSet<Tenant> Tenants { get; }
    DbSet<Department> Departments { get; }
    DbSet<AuditLog> AuditLogs { get; }
    DbSet<FileEntry> FileEntries { get; }
    DbSet<FileMetadata> FileMetadatas { get; }
    DbSet<Folder> Folders { get; }
    DbSet<CleanArchCqrs.Domain.Entities.FileShare> FileShares { get; }
    DbSet<UserStorageQuota> UserStorageQuotas { get; }
    DbSet<AuthorizationOperation> AuthorizationOperations { get; }
    DbSet<OutboxMessage> OutboxMessages { get; }
    DbSet<AuthorizationScope> AuthorizationScopes { get; }
    DbSet<QuotaReservation> QuotaReservations { get; }
    DbSet<StorageProvider> StorageProviders { get; }
    DbSet<QuotaRequest> QuotaRequests { get; }
    DbSet<QuotaHistory> QuotaHistories { get; }
    DbSet<QuotaGrant> QuotaGrants { get; }
    DbSet<Notification> Notifications { get; }
    DbSet<QuotaAllocation> QuotaAllocations { get; }
    DbSet<ExternalFolder> ExternalFolders { get; }
    DbSet<QuotaLockNotice> QuotaLockNotices { get; }
    DbSet<DepartmentSharedLink> DepartmentSharedLinks { get; }
    DbSet<DelegationAssignment> DelegationAssignments { get; }

    Microsoft.EntityFrameworkCore.Infrastructure.DatabaseFacade Database { get; }
    Microsoft.EntityFrameworkCore.ChangeTracking.ChangeTracker ChangeTracker { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
