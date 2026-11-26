using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Infrastructure.StorageMigrations;
using CloudDms.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.SystemAdmin.StorageMigrations;
using CleanArchCqrs.Domain.Enums;
using Moq;
using System.Security.Cryptography;

namespace CloudDms.IntegrationTests.StorageMigrations;

[CollectionDefinition("Storage migration MySQL", DisableParallelization = true)]
public sealed class StorageMigrationMySqlCollection : ICollectionFixture<MySqlFixture> { }

[Collection("Storage migration MySQL")]
public sealed class StorageMigrationFenceIntegrationTests(MySqlFixture mysql)
{
    private sealed class Protector : IMigrationCheckpointProtector
    { public string Protect(string value) => value; public string Unprotect(string value) => value; }
    private sealed class Endpoint(string account) : IStorageMigrationEndpoint
    {
        public readonly Dictionary<string, byte[]> Objects = new();
        public Task<StorageMigrationIdentity> IdentityAsync(CancellationToken ct) => Task.FromResult(new StorageMigrationIdentity("GoogleDrive", account, account + "-root"));
        public Task<MigrationObject> InspectAsync(string key, CancellationToken ct) => Objects.TryGetValue(key, out var bytes)
            ? Task.FromResult(new MigrationObject(key, bytes.Length, "application/octet-stream", "1", Convert.ToHexString(SHA256.HashData(bytes))))
            : throw new StorageMigrationObjectNotFoundException();
        public Task<Stream> ReadAsync(string key, string fingerprint, long offset, long length, CancellationToken ct)
            => Task.FromResult<Stream>(new MemoryStream(Objects[key].AsSpan((int)offset, (int)length).ToArray()));
        public Task<string> PrepareAsync(Guid item, string? parent, string mime, long size, CancellationToken ct) => Task.FromResult(item.ToString());
        public Task<string> BeginAsync(string key, string? parent, string mime, long size, CancellationToken ct) => Task.FromResult(key);
        public Task<long> OffsetAsync(string session, long size, CancellationToken ct) => Task.FromResult(0L);
        public Task<long> PutAsync(string session, long offset, long total, byte[] bytes, int count, CancellationToken ct)
        { Objects[session] = bytes.AsSpan(0, count).ToArray(); return Task.FromResult((long)count); }
        public Task DeleteAsync(string key, CancellationToken ct) { Objects.Remove(key); return Task.CompletedTask; }
        public Task AbortAsync(string session, CancellationToken ct) => Task.CompletedTask;
        public void Dispose() { }
    }
    private MigrationOperationGate Gate()
    {
        using var db = mysql.CreateDbContext();
        return new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["ConnectionStrings:DefaultConnection"] = db.Database.GetConnectionString() }).Build());
    }
    [Fact]
    public async Task TenantCutoverAndCleanupCommitWithRealForeignKeysAndCounters()
    {
        await using var db = mysql.CreateDbContext(enableRetryOnFailure: true);
        var suffix = Guid.NewGuid().ToString("N");
        var tenant = new Tenant(Guid.NewGuid(), "Migration fixture", "M" + suffix[..8], 120) { StorageUsedBytes = 3 };
        var department = new Department(Guid.NewGuid(), tenant.Id, "Fixture", "D" + suffix[..6]);
        var owner = new User(tenant.Id, department.Id, suffix + "@example.invalid", "Fixture", "Owner", null);
        var admin = new User(null, null, "admin-" + suffix + "@example.invalid", "Fixture", "Admin", null);
        var source = new StorageProvider { Name = "source-" + suffix, Type = StorageProviderType.GoogleDrive, ConfigEncrypted = "source-fixture", TotalCapacityBytes = 10000, UsedCapacityBytes = 3 };
        var target = new StorageProvider { Name = "target-" + suffix, Type = StorageProviderType.GoogleDrive, ConfigEncrypted = "target-fixture", TotalCapacityBytes = 10000 };
        var root = new QuotaAllocation { TenantId = tenant.Id, OwnerId = tenant.Id, OwnerKind = QuotaOwnerKind.Tenant, StorageProviderId = source.Id, GrantedBytes = 100, UsedBytes = 3 }; root.RootAllocationId = root.Id;
        var existing = new QuotaAllocation { TenantId = tenant.Id, OwnerId = tenant.Id, OwnerKind = QuotaOwnerKind.Tenant, StorageProviderId = target.Id, GrantedBytes = 20 }; existing.RootAllocationId = existing.Id;
        var file = new FileEntry { TenantId = tenant.Id, OwnerId = owner.Id, DepartmentId = department.Id, OwningDepartmentId = department.Id,
            DriveOwnerId = owner.Id, Name = "binned.txt", StorageKey = "original", StorageProviderId = source.Id, QuotaAllocationId = root.Id,
            SizeBytes = 3, ContentType = "application/octet-stream", Lifecycle = FileLifecycle.Binned, IsDeleted = true };
        db.Tenants.Add(tenant); db.Departments.Add(department); db.Users.AddRange(owner, admin); db.StorageProviders.AddRange(source, target);
        db.QuotaAllocations.AddRange(root, existing); db.FileEntries.Add(file);
        db.FileContentVersions.Add(new FileContentVersion { TenantId = tenant.Id, FileId = file.Id, ProviderId = source.Id, ObjectKey = "original", SizeBytes = 3, ScanStatus = FileScanStatus.Clean, ContentType = file.ContentType });
        await db.SaveChangesAsync();
        var from = new Endpoint("source"); from.Objects["original"] = [1, 2, 3]; var to = new Endpoint("target");
        var endpoints = new Mock<IStorageMigrationEndpointFactory>(); endpoints.Setup(x => x.Supports(StorageProviderType.GoogleDrive, StorageProviderType.GoogleDrive)).Returns(true);
        endpoints.Setup(x => x.Create(It.IsAny<StorageProvider>())).Returns<StorageProvider>(p => p.Id == source.Id ? from : to);
        var storage = new Mock<IStorageService>(); storage.Setup(x => x.GetProviderQuotaAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new StorageQuotaDto(10000, 0, 10000));
        var factory = new Mock<IStorageServiceFactory>(); factory.Setup(x => x.CreateService(It.IsAny<StorageProvider>())).Returns(storage.Object);
        var folders = new Mock<IExternalFolderService>(); folders.Setup(x => x.EnsureFolderAsync(It.IsAny<StorageProvider>(), It.IsAny<IStorageService>(), It.IsAny<StorageNode>(), It.IsAny<CancellationToken>())).ReturnsAsync("parent");
        var actor = new Mock<ICurrentUserService>(); actor.SetupGet(x => x.UserId).Returns(admin.Id); actor.SetupGet(x => x.Role).Returns("SystemAdmin");
        var service = new StorageMigrationService(db, actor.Object, endpoints.Object, factory.Object, folders.Object, new Protector());
        Exception? failure = null; db.SaveChangesFailed += (_, e) => failure = e.Exception;
        await using var fence = await Gate().EnterAsync(null, true, default);
        var job = await service.CreateAsync(source.Id, target.Id, Guid.NewGuid().ToString(), default);
        await service.ActAsync(job.Id, "validate", job.Revision, default);
        for (var n = 0; n < 10; n++) { await service.ProcessOneAsync(default); job = await service.GetAsync(job.Id, default); if (job.State is "Ready" or "Blocked") break; }
        Assert.True(job.State == "Ready", job.ErrorCode + " " + failure?.GetBaseException().Message);
        await service.ActAsync(job.Id, "start", job.Revision, default);
        for (var n = 0; n < 20; n++) { await service.ProcessOneAsync(default); job = await service.GetAsync(job.Id, default); if (job.State is "Migrated" or "Blocked") break; }
        Assert.True(job.State == "Migrated", job.ErrorCode + " " + failure?.GetBaseException().Message);
        db.ChangeTracker.Clear(); file = await db.FileEntries.SingleAsync(x => x.Id == file.Id);
        Assert.Equal(target.Id, file.StorageProviderId); Assert.Equal(existing.Id, file.QuotaAllocationId); Assert.True(file.IsDeleted);
        Assert.Equal(120, (await db.QuotaAllocations.SingleAsync(x => x.Id == existing.Id)).GrantedBytes);
        Assert.False(await db.QuotaAllocations.AnyAsync(x => x.Id == root.Id));
        Assert.Equal(3, (await db.StorageProviders.SingleAsync(x => x.Id == target.Id)).UsedCapacityBytes);
        var persisted = await db.StorageMigrationJobs.SingleAsync(x => x.Id == job.Id); persisted.CleanupAfter = DateTimeOffset.UtcNow.AddMinutes(-1); await db.SaveChangesAsync();
        await service.ActAsync(job.Id, "cleanup", job.Revision, default);
        for (var n = 0; n < 10; n++) { await service.ProcessOneAsync(default); job = await service.GetAsync(job.Id, default); if (job.State is "Completed" or "Blocked") break; }
        Assert.True(job.State == "Completed", job.ErrorCode + " " + failure?.GetBaseException().Message);
        Assert.Empty(from.Objects); Assert.False(await db.StorageMigrationProviderLocks.AnyAsync(x => x.JobId == job.Id));
        Assert.Equal(0, (await db.StorageProviders.SingleAsync(x => x.Id == source.Id)).MigrationRetainedBytes);
        Assert.Equal(3, (await db.Tenants.SingleAsync(x => x.Id == tenant.Id)).StorageUsedBytes);
    }
    [Fact]
    public async Task IndependentSharedWritersRunTogetherAndExclusiveCutoverWaitsForBoth()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var firstGate = Gate(); var secondGate = Gate();
        await using var first = await firstGate.EnterAsync(Guid.NewGuid(), false, timeout.Token);
        await using var second = await secondGate.EnterAsync(Guid.NewGuid(), false, timeout.Token);
        Assert.NotNull(first); Assert.NotNull(second);
        var exclusive = secondGate.EnterAsync(null, true, timeout.Token);
        await Task.Delay(200, timeout.Token); Assert.False(exclusive.IsCompleted);
        await first!.DisposeAsync(); Assert.False(exclusive.IsCompleted);
        await second!.DisposeAsync(); await using var lease = await exclusive;
        Assert.NotNull(lease);
    }
    [Fact]
    public async Task MaintenanceBlocksAffectedWritersAndBackgroundWorkUntilCutover()
    {
        await using var db = mysql.CreateDbContext();
        var tenant = Guid.NewGuid(); var job = new StorageMigrationJob { SourceProviderId = Guid.NewGuid(),
            DestinationProviderId = Guid.NewGuid(), RequestedBy = Guid.NewGuid(), RequestKey = Guid.NewGuid().ToString(), Maintenance = true, Participating = true };
        var participation = new StorageMigrationTenant { JobId = job.Id, TenantId = tenant };
        db.StorageMigrationJobs.Add(job); db.StorageMigrationTenants.Add(participation); await db.SaveChangesAsync();
        try
        {
            var gate = Gate();
            await using var affected = await gate.EnterAsync(tenant, false, default); Assert.Null(affected);
            await using var background = await gate.EnterAsync(null, false, default); Assert.Null(background);
            await using (var unrelated = await gate.EnterAsync(Guid.NewGuid(), false, default)) Assert.NotNull(unrelated);
            participation.CutOver = true; await db.SaveChangesAsync();
            await using var moved = await gate.EnterAsync(tenant, false, default); Assert.NotNull(moved);
        }
        finally { job.Maintenance = false; job.Participating = false; await db.SaveChangesAsync(); }
    }
}
