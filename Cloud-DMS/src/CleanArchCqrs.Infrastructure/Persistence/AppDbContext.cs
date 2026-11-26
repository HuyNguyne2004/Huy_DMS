using System.Linq.Expressions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Common;
using CleanArchCqrs.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Infrastructure.Persistence;

/// <summary>
/// Entity Framework Core DbContext for the application.
/// </summary>
public class AppDbContext : DbContext, IApplicationDbContext
{
    public Guid? MigrationActorTenantId => _currentUserService?.TenantId;
    public DbSet<StorageMigrationJob> StorageMigrationJobs => Set<StorageMigrationJob>();
    public DbSet<StorageMigrationProviderLock> StorageMigrationProviderLocks => Set<StorageMigrationProviderLock>();
    public DbSet<StorageMigrationTenant> StorageMigrationTenants => Set<StorageMigrationTenant>();
    public DbSet<StorageMigrationItem> StorageMigrationItems => Set<StorageMigrationItem>();
    private readonly IDateTimeProvider _dateTimeProvider;
    private readonly ICurrentUserService? _currentUserService;

    public AppDbContext(
        DbContextOptions<AppDbContext> options,
        IDateTimeProvider dateTimeProvider,
        ICurrentUserService? currentUserService = null)
        : base(options)
    {
        _dateTimeProvider = dateTimeProvider;
        _currentUserService = currentUserService;
    }

    public DbSet<FileContentVersion> FileContentVersions => Set<FileContentVersion>();
    public DbSet<ArchiveMember> ArchiveMembers => Set<ArchiveMember>();
    public DbSet<FileSearchGeneration> FileSearchGenerations => Set<FileSearchGeneration>();
    public DbSet<FileTextChunk> FileTextChunks => Set<FileTextChunk>();
    public DbSet<FilePreviewArtifact> FilePreviewArtifacts => Set<FilePreviewArtifact>();
    public DbSet<DocumentOutboxMessage> DocumentOutboxMessages => Set<DocumentOutboxMessage>();
    public DbSet<FileUploadSession> FileUploadSessions => Set<FileUploadSession>();
    public DbSet<LegacyUploadIntent> LegacyUploadIntents => Set<LegacyUploadIntent>();
    public DbSet<Team> Teams => Set<Team>();
    public DbSet<TeamMember> TeamMembers => Set<TeamMember>();
    public DbSet<ResourceGrant> ResourceGrants => Set<ResourceGrant>();

    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<Department> Departments => Set<Department>();
    public DbSet<User> Users => Set<User>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Permission> Permissions => Set<Permission>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<FileEntry> FileEntries => Set<FileEntry>();
    public DbSet<FileMetadata> FileMetadatas => Set<FileMetadata>();
    public DbSet<Folder> Folders => Set<Folder>();
    public DbSet<CleanArchCqrs.Domain.Entities.FileShare> FileShares => Set<CleanArchCqrs.Domain.Entities.FileShare>();
    public DbSet<UserStorageQuota> UserStorageQuotas => Set<UserStorageQuota>();
    public DbSet<AuthorizationOperation> AuthorizationOperations => Set<AuthorizationOperation>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<AuthorizationScope> AuthorizationScopes => Set<AuthorizationScope>();
    public DbSet<QuotaReservation> QuotaReservations => Set<QuotaReservation>();
    public DbSet<StorageProvider> StorageProviders => Set<StorageProvider>();
    public DbSet<QuotaRequest> QuotaRequests => Set<QuotaRequest>();
    public DbSet<QuotaGrant> QuotaGrants => Set<QuotaGrant>();
    public DbSet<QuotaHistory> QuotaHistories => Set<QuotaHistory>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<QuotaAllocation> QuotaAllocations => Set<QuotaAllocation>();
    public DbSet<ExternalFolder> ExternalFolders => Set<ExternalFolder>();
    public DbSet<QuotaLockNotice> QuotaLockNotices => Set<QuotaLockNotice>();
    public DbSet<DepartmentSharedLink> DepartmentSharedLinks => Set<DepartmentSharedLink>();
    public DbSet<DelegationAssignment> DelegationAssignments => Set<DelegationAssignment>();

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        UpdateAuditableEntities();

        return await base.SaveChangesAsync(cancellationToken);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        ApplyTenantScope(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
    }

    private void ApplyTenantScope(ModelBuilder modelBuilder)
    {
        var currentRole = _currentUserService?.Role;
        if (!string.IsNullOrWhiteSpace(currentRole) && currentRole.Equals("SystemAdmin", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var currentTenantId = _currentUserService?.TenantId;
        if (!currentTenantId.HasValue)
        {
            return;
        }

        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            var tenantProperty = entityType.FindProperty("TenantId");
            if (tenantProperty == null || tenantProperty.PropertyInfo == null)
            {
                continue;
            }

            var parameter = Expression.Parameter(entityType.ClrType, "entity");
            var property = Expression.Property(parameter, tenantProperty.PropertyInfo);
            Expression predicate;

            if (tenantProperty.ClrType == typeof(Guid?))
            {
                var nullCheck = Expression.Equal(property, Expression.Constant(null, typeof(Guid?)));
                var matchCheck = Expression.Equal(property, Expression.Constant(currentTenantId.Value, typeof(Guid?)));
                predicate = Expression.OrElse(nullCheck, matchCheck);
            }
            else
            {
                predicate = Expression.Equal(property, Expression.Constant(currentTenantId.Value, tenantProperty.ClrType));
            }

            var lambda = Expression.Lambda(predicate, parameter);
            entityType.SetQueryFilter(lambda);
        }
    }

    private void UpdateAuditableEntities()
    {
        var entries = ChangeTracker
            .Entries<BaseEntity>()
            .Where(entry =>
                entry.State == EntityState.Added ||
                entry.State == EntityState.Modified);

        foreach (var entry in entries)
        {
            if (entry.State == EntityState.Added)
            {
                entry.Property(nameof(BaseEntity.CreatedAt)).CurrentValue =
                    _dateTimeProvider.UtcNow;
            }
            else if (entry.State == EntityState.Modified)
            {
                entry.Property(nameof(BaseEntity.UpdatedAt)).CurrentValue =
                    _dateTimeProvider.UtcNow;
            }
        }
    }
}
