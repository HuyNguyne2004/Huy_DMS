using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Common;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Services;
using CloudDms.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CloudDms.IntegrationTests.Quota;

[CollectionDefinition("Purge quota release MySQL", DisableParallelization = true)]
public sealed class PurgeQuotaReleaseMySqlCollection : ICollectionFixture<MySqlFixture> { }

/// <summary>
/// Integration tests for quota release during file purge (Task 3).
/// Verifies both the legacy path (QuotaAllocationId row no longer exists)
/// and EmptyTrash releasing all files and department used bytes.
/// These tests require a real MySQL instance (launched by MySqlFixture).
/// </summary>
[Collection("Purge quota release MySQL")]
public sealed class PurgeQuotaReleaseIntegrationTests(MySqlFixture mysql)
{
    // -----------------------------------------------------------------------
    // No-op stubs required by DriveTrashService
    // -----------------------------------------------------------------------

    private sealed class NoOpPhysicalMoveService : IPhysicalMoveService
    {
        public Task MoveAsync(StorageNode moved, StorageNode? newParent, DriveRef drive, CancellationToken ct)
            => Task.CompletedTask;
    }

    private sealed class NoOpStorageService : IStorageService, IStorageServiceFactory
    {
        public IStorageService CreateService(StorageProvider provider) => this;
        public IStorageService CreateServiceFromRawConfig(StorageProviderType type, string rawConfigJson) => this;
        public Task<string> UploadFileAsync(Stream stream, string fileName, string contentType, string? parentFolderId = null, CancellationToken cancellationToken = default)
            => Task.FromResult(Guid.NewGuid().ToString("N"));
        public Task<Stream> DownloadFileAsync(string storageKey, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public Task<bool> DeleteFileAsync(string storageKey, CancellationToken cancellationToken = default)
            => Task.FromResult(true);
        public Task<StorageQuotaDto> GetProviderQuotaAsync(CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public Task<string> CreateFolderAsync(string folderName, string? parentFolderId = null, CancellationToken cancellationToken = default)
            => Task.FromResult(Guid.NewGuid().ToString("N"));
        public Task<string?> FindFolderIdByNameAsync(string folderName, string? parentFolderId = null, CancellationToken cancellationToken = default)
            => Task.FromResult<string?>(null);
        public Task MoveItemAsync(string itemId, string newParentFolderId, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
        public Task DeleteFolderAsync(string folderId, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }

    private sealed class NoOpQuotaLockMonitor : CleanArchCqrs.Application.Features.Quota.Locking.IQuotaLockMonitor
    {
        public Task<CleanArchCqrs.Application.Features.Quota.Locking.LockReevaluationResult> ReevaluateAsync(
            CleanArchCqrs.Application.Features.Quota.Locking.LockReevaluation request, CancellationToken ct)
            => Task.FromResult(new CleanArchCqrs.Application.Features.Quota.Locking.LockReevaluationResult(new System.Collections.Generic.HashSet<Guid>()));
    }

    private sealed class NoOpAlertMonitor : CleanArchCqrs.Application.Features.SystemAdmin.Services.IStorageProviderAlertMonitor
    {
        public Task ReevaluateAsync(Guid providerId, CancellationToken ct = default) => Task.CompletedTask;
        public Task ReportFullAsync(Guid providerId, CancellationToken ct = default) => Task.CompletedTask;
    }

    private DriveTrashService CreateTrashService(AppDbContext db)
    {
        var releaseWriter = new MySqlQuotaReleaseWriter(db);
        var storageFactory = new NoOpStorageService();
        return new DriveTrashService(
            db,
            new NoOpPhysicalMoveService(),
            releaseWriter,
            storageFactory,
            new NoOpAlertMonitor(),
            new NoOpQuotaLockMonitor(),
            NullLogger<DriveTrashService>.Instance);
    }

    // -----------------------------------------------------------------------
    // Test 1: Legacy path — QuotaAllocationId points to a non-existent row
    // -----------------------------------------------------------------------

    /// <summary>
    /// FileEntry.QuotaAllocationId = a Guid that does not exist in QuotaAllocations.
    /// After PurgeFileAsync the legacy path runs:
    ///   UserStorageQuota.UsedBytes:   1000 → 600  (−400)
    ///   Department.UsedBytes:         1000 → 600  (−400)
    ///   Tenant.StorageUsedBytes:      1000 → 600  (−400)
    /// </summary>
    [Fact]
    public async Task Purge_FileWhoseAllocationRowNoLongerExists_ReleasesViaLegacyPath()
    {
        // ── Arrange ──────────────────────────────────────────────────────────
        await using var seed = mysql.CreateDbContext();

        var tenantId = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var providerId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var phantomAllocationId = Guid.NewGuid(); // does NOT exist in DB

        seed.StorageProviders.Add(new StorageProvider
        {
            Id = providerId,
            Name = "LegacyPath-" + Guid.NewGuid().ToString("N")[..6],
            TotalCapacityBytes = 10_000,
            UsedCapacityBytes = 400,
            IsActive = true,
            ConfigEncrypted = string.Empty
        });

        seed.Tenants.Add(new Tenant(tenantId, "LegacyTenant", "LP" + Guid.NewGuid().ToString("N")[..6], 5000)
        {
            StorageUsedBytes = 1000
        });

        seed.Departments.Add(new Department
        {
            Id = deptId,
            TenantId = tenantId,
            Name = "LegacyDept",
            Code = "LD" + Guid.NewGuid().ToString("N")[..4],
            QuotaBytes = 5000,
            UsedBytes = 1000
        });

        seed.Users.Add(new User(tenantId, deptId, $"legacy-{Guid.NewGuid():N}@example.test", "L", "U", null)
        {
            Id = userId
        });

        seed.UserStorageQuotas.Add(new UserStorageQuota
        {
            UserId = userId,
            DepartmentId = deptId,
            QuotaBytes = 5000,
            UsedBytes = 1000
        });

        seed.FileEntries.Add(new FileEntry
        {
            Id = fileId,
            TenantId = tenantId,
            OwnerId = userId,
            OwningDepartmentId = deptId,
            StorageProviderId = providerId,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = userId,
            Name = "purge-me.txt",
            StorageKey = Guid.NewGuid().ToString("N"),
            ContentType = "text/plain",
            SizeBytes = 400,
            Lifecycle = FileLifecycle.Binned,
            IsDeleted = true,
            DeletedAt = DateTime.UtcNow.AddDays(-1),
            // Key: points to a phantom allocation that does not exist
            QuotaAllocationId = phantomAllocationId
        });

        await seed.SaveChangesAsync();

        // ── Act ──────────────────────────────────────────────────────────────
        await using var act = mysql.CreateDbContext();
        var trashService = CreateTrashService(act);
        await trashService.PurgeFileAsync(fileId, CancellationToken.None);

        // ── Assert ───────────────────────────────────────────────────────────
        await using var verify = mysql.CreateDbContext();

        var tenant = await verify.Tenants.IgnoreQueryFilters().SingleAsync(t => t.Id == tenantId);
        Assert.Equal(600, tenant.StorageUsedBytes);

        var dept = await verify.Departments.IgnoreQueryFilters().SingleAsync(d => d.Id == deptId);
        Assert.Equal(600, dept.UsedBytes);

        var quota = await verify.UserStorageQuotas.IgnoreQueryFilters().SingleAsync(q => q.UserId == userId);
        Assert.Equal(600, quota.UsedBytes);

        var file = await verify.FileEntries.IgnoreQueryFilters().SingleAsync(f => f.Id == fileId);
        Assert.Equal(FileLifecycle.Purging, file.Lifecycle);
        Assert.NotNull(file.QuotaReleasedAt);
    }

    // -----------------------------------------------------------------------
    // Test 2: EmptyTrash — purge all binned files and check department/tenant
    // -----------------------------------------------------------------------

    /// <summary>
    /// Seeds 3 binned top-level files belonging to the same user.
    /// Calls PurgeFileAsync for each (simulating EmptyTrash).
    /// After all purges:
    ///   Department.UsedBytes and Tenant.StorageUsedBytes both drop by the total size of those files.
    /// </summary>
    [Fact]
    public async Task EmptyTrash_ReleasesAllFiles_AndDepartmentUsedBytes()
    {
        // ── Arrange ──────────────────────────────────────────────────────────
        await using var seed = mysql.CreateDbContext();

        var tenantId = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var providerId = Guid.NewGuid();

        seed.StorageProviders.Add(new StorageProvider
        {
            Id = providerId,
            Name = "EmptyTrash-" + Guid.NewGuid().ToString("N")[..6],
            TotalCapacityBytes = 100_000,
            UsedCapacityBytes = 900,
            IsActive = true,
            ConfigEncrypted = string.Empty
        });

        seed.Tenants.Add(new Tenant(tenantId, "TrashTenant", "TT" + Guid.NewGuid().ToString("N")[..6], 100_000)
        {
            StorageUsedBytes = 900
        });

        seed.Departments.Add(new Department
        {
            Id = deptId,
            TenantId = tenantId,
            Name = "TrashDept",
            Code = "TD" + Guid.NewGuid().ToString("N")[..4],
            QuotaBytes = 100_000,
            UsedBytes = 900
        });

        seed.Users.Add(new User(tenantId, deptId, $"trash-{Guid.NewGuid():N}@example.test", "T", "U", null)
        {
            Id = userId
        });

        seed.UserStorageQuotas.Add(new UserStorageQuota
        {
            UserId = userId,
            DepartmentId = deptId,
            QuotaBytes = 100_000,
            UsedBytes = 900
        });

        // 3 top-level binned files (TrashedWithFolderId == null) — sizes 100, 200, 600 = 900 total
        var fileSizes = new long[] { 100, 200, 600 };
        var fileIds = new List<Guid>();

        foreach (var size in fileSizes)
        {
            var fid = Guid.NewGuid();
            fileIds.Add(fid);
            seed.FileEntries.Add(new FileEntry
            {
                Id = fid,
                TenantId = tenantId,
                OwnerId = userId,
                OwningDepartmentId = deptId,
                StorageProviderId = providerId,
                DriveKind = DriveKind.Personal,
                DriveOwnerId = userId,
                Name = $"trash-{size}.txt",
                StorageKey = Guid.NewGuid().ToString("N"),
                ContentType = "text/plain",
                SizeBytes = size,
                Lifecycle = FileLifecycle.Binned,
                IsDeleted = true,
                DeletedAt = DateTime.UtcNow.AddDays(-2),
                TrashedWithFolderId = null  // top-level binned files
            });
        }

        await seed.SaveChangesAsync();

        // ── Act: purge all top-level binned files (same as EmptyTrash for personal drive) ──
        foreach (var fid in fileIds)
        {
            await using var act = mysql.CreateDbContext();
            var trashService = CreateTrashService(act);
            await trashService.PurgeFileAsync(fid, CancellationToken.None);
        }

        // ── Assert ───────────────────────────────────────────────────────────
        await using var verify = mysql.CreateDbContext();

        var tenant = await verify.Tenants.IgnoreQueryFilters().SingleAsync(t => t.Id == tenantId);
        Assert.Equal(0, tenant.StorageUsedBytes);

        var dept = await verify.Departments.IgnoreQueryFilters().SingleAsync(d => d.Id == deptId);
        Assert.Equal(0, dept.UsedBytes);

        var quota = await verify.UserStorageQuotas.IgnoreQueryFilters().SingleAsync(q => q.UserId == userId);
        Assert.Equal(0, quota.UsedBytes);

        foreach (var fid in fileIds)
        {
            var file = await verify.FileEntries.IgnoreQueryFilters().SingleAsync(f => f.Id == fid);
            Assert.Equal(FileLifecycle.Purging, file.Lifecycle);
            Assert.NotNull(file.QuotaReleasedAt);
        }
    }
}
