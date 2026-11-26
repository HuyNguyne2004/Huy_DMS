using System.Security.Cryptography;
using System.IO.Compression;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.SystemAdmin.StorageMigrations;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Tests.Files;

public class StorageMigrationTests
{
    private sealed class Protector : IMigrationCheckpointProtector { public string Protect(string s) => "protected:" + s; public string Unprotect(string s) => s[10..]; }
    private sealed class Endpoint(string identity) : IStorageMigrationEndpoint
    {
        public Dictionary<string, byte[]> Objects { get; } = new();
        public Dictionary<string, string> Mimes { get; } = new();
        private readonly Dictionary<string, (string Key, MemoryStream Data)> sessions = new();
        public bool Corrupt { get; set; }
        public int Deletes { get; private set; }
        public Task<StorageMigrationIdentity> IdentityAsync(CancellationToken ct) => Task.FromResult(new StorageMigrationIdentity("GoogleDrive", identity.Split(':')[0], identity.Split(':')[1]));
        public Task<MigrationObject> InspectAsync(string key, CancellationToken ct)
        {
            if (!Objects.TryGetValue(key, out var bytes)) throw new StorageMigrationObjectNotFoundException();
            return Task.FromResult(new MigrationObject(key, bytes.Length, Mimes.GetValueOrDefault(key, "application/octet-stream"), "stable", Convert.ToHexString(SHA256.HashData(bytes))));
        }
        public Task<Stream> ReadAsync(string key, string fingerprint, long offset, long length, CancellationToken ct)
            => Task.FromResult<Stream>(new MemoryStream(Objects[key].AsSpan((int)offset, (int)length).ToArray()));
        public Task<string> PrepareAsync(Guid id, string? parent, string mime, long size, CancellationToken ct) => Task.FromResult(id.ToString());
        public Task<string> BeginAsync(string key, string? parent, string mime, long size, CancellationToken ct)
        { sessions[key] = (key, new MemoryStream()); Mimes[key] = mime; return Task.FromResult(key); }
        public Task<long> OffsetAsync(string session, long size, CancellationToken ct) => Task.FromResult(sessions[session].Data.Length);
        public Task<long> PutAsync(string session, long offset, long total, byte[] bytes, int count, CancellationToken ct)
        {
            var s = sessions[session]; s.Data.Write(bytes, 0, count);
            if (s.Data.Length == total) { Objects[s.Key] = s.Data.ToArray(); if (Corrupt && count > 0) Objects[s.Key][0] ^= 1; }
            return Task.FromResult(s.Data.Length);
        }
        public Task DeleteAsync(string key, CancellationToken ct) { Objects.Remove(key); Deletes++; return Task.CompletedTask; }
        public Task AbortAsync(string session, CancellationToken ct) { sessions.Remove(session); return Task.CompletedTask; }
        public void Dispose() { }
    }
    private sealed class Fixture : IDisposable
    {
        public readonly Infrastructure.Persistence.AppDbContext Db = TestDbContextFactory.Create();
        public readonly Endpoint Source = new("source:source-root"), Target = new("target:target-root");
        public readonly StorageProvider From = new() { Type = StorageProviderType.GoogleDrive, IsActive = true, UsedCapacityBytes = 3, TotalCapacityBytes = 1000, ConfigEncrypted = "source-config" };
        public readonly StorageProvider To = new() { Type = StorageProviderType.GoogleDrive, IsActive = true, TotalCapacityBytes = 1000, ConfigEncrypted = "target-config" };
        public readonly Guid Tenant = Guid.NewGuid(), Owner = Guid.NewGuid();
        public readonly FileEntry File;
        public readonly StorageMigrationService Service;
        public Fixture(string role = "SystemAdmin", bool existingAllocation = false)
        {
            Source.Objects["source-object"] = [1, 2, 3];
            var quota = new QuotaAllocation { TenantId = Tenant, StorageProviderId = From.Id, OwnerKind = QuotaOwnerKind.Tenant,
                OwnerId = Tenant, GrantedBytes = 100, UsedBytes = 3 }; quota.RootAllocationId = quota.Id;
            File = new FileEntry { TenantId = Tenant, OwnerId = Owner, Name = "original.txt", StorageKey = "source-object",
                StorageProviderId = From.Id, QuotaAllocationId = quota.Id, SizeBytes = 3, DriveOwnerId = Owner, Lifecycle = FileLifecycle.Active };
            Db.StorageProviders.AddRange(From, To); Db.QuotaAllocations.Add(quota); Db.FileEntries.Add(File);
            Db.FileContentVersions.Add(new FileContentVersion { TenantId = Tenant, FileId = File.Id, ProviderId = From.Id,
                ObjectKey = "source-object", SizeBytes = 3, ContentType = "application/octet-stream", ScanStatus = FileScanStatus.Clean });
            if (existingAllocation)
            {
                var other = new QuotaAllocation { TenantId = Tenant, StorageProviderId = To.Id, OwnerKind = QuotaOwnerKind.Tenant,
                    OwnerId = Tenant, GrantedBytes = 20 }; other.RootAllocationId = other.Id; Db.QuotaAllocations.Add(other);
            }
            Db.SaveChanges();
            var actor = new Mock<ICurrentUserService>(); actor.SetupGet(x => x.UserId).Returns(Owner); actor.SetupGet(x => x.Role).Returns(role);
            var endpoints = new Mock<IStorageMigrationEndpointFactory>(); endpoints.Setup(x => x.Supports(From.Type, To.Type)).Returns(true);
            endpoints.Setup(x => x.Create(It.IsAny<StorageProvider>())).Returns<StorageProvider>(p => p.Id == From.Id ? Source : Target);
            var storage = new Mock<IStorageService>(); storage.Setup(x => x.GetProviderQuotaAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new StorageQuotaDto(1000, 0, 1000));
            var factory = new Mock<IStorageServiceFactory>(); factory.Setup(x => x.CreateService(It.IsAny<StorageProvider>())).Returns(storage.Object);
            var folders = new Mock<IExternalFolderService>(); folders.Setup(x => x.EnsureFolderAsync(It.IsAny<StorageProvider>(), It.IsAny<IStorageService>(), It.IsAny<StorageNode>(), It.IsAny<CancellationToken>())).ReturnsAsync("parent");
            Service = new(Db, actor.Object, endpoints.Object, factory.Object, folders.Object, new Protector(), new Infrastructure.Archives.ZipRangeExtractor());
        }
        public async Task<StorageMigrationView> Ready()
        {
            var j = await Service.CreateAsync(From.Id, To.Id, Guid.NewGuid().ToString(), default);
            await Service.ActAsync(j.Id, "validate", j.Revision, default);
            for (var i = 0; i < 10; i++) { await Service.ProcessOneAsync(default); j = await Service.GetAsync(j.Id, default); if (j.State is "Ready" or "Blocked") break; }
            Assert.Equal("Ready", j.State); return j;
        }
        public async Task<StorageMigrationView> Run(StorageMigrationView j)
        {
            for (var i = 0; i < 25; i++) { Db.ChangeTracker.Clear(); await Service.ProcessOneAsync(default); j = await Service.GetAsync(j.Id, default); if (j.State is "Migrated" or "Blocked" or "Cancelled" or "Completed" or "CompletedPartial") break; }
            return j;
        }
        public void Dispose() => Db.Dispose();
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task MovesBytesAndQuotaPreservesIdsAndRequiresSeparateCleanup(bool existingAllocation)
    {
        using var f = new Fixture(existingAllocation: existingAllocation);
        var j = await f.Ready(); j = await f.Service.ActAsync(j.Id, "start", j.Revision, default);
        j = await f.Run(j); Assert.Equal("Migrated", j.State);
        var drained = await f.Db.StorageProviders.SingleAsync(x => x.Id == f.From.Id);
        Assert.True(drained.MigrationReadOnly);
        Assert.Equal(0, CleanArchCqrs.Application.Features.Quota.Allocation.ProviderCapacity.AvailableForGrant(drained, 0));
        var file = await f.Db.FileEntries.SingleAsync();
        Assert.Equal(f.File.Id, file.Id); Assert.Equal("original.txt", file.Name); Assert.Equal(f.To.Id, file.StorageProviderId);
        Assert.Equal(new byte[] { 1, 2, 3 }, f.Target.Objects[file.StorageKey]); Assert.True(f.Source.Objects.ContainsKey("source-object"));
        var allocation = await f.Db.QuotaAllocations.SingleAsync();
        Assert.Equal(existingAllocation ? 120 : 100, allocation.GrantedBytes); Assert.Equal(3, allocation.UsedBytes);
        Assert.Equal(allocation.Id, file.QuotaAllocationId);
        Assert.Equal(FileScanStatus.Clean, (await f.Db.FileContentVersions.SingleAsync()).ScanStatus);
        await Assert.ThrowsAsync<StorageMigrationException>(() => f.Service.ActAsync(j.Id, "cleanup", j.Revision, default));
        var stored = await f.Db.StorageMigrationJobs.SingleAsync(); stored.CleanupAfter = DateTimeOffset.UtcNow.AddMinutes(-1); await f.Db.SaveChangesAsync();
        j = await f.Service.ActAsync(j.Id, "cleanup", j.Revision, default);
        j = await f.Run(j); Assert.Equal("Completed", j.State); Assert.Empty(f.Source.Objects);
        Assert.Equal(0, (await f.Db.StorageProviders.SingleAsync(x => x.Id == f.From.Id)).MigrationRetainedBytes);
    }
    [Fact]
    public async Task CorruptCopyNeverSwitchesOrDeletesSource()
    {
        using var f = new Fixture(); var j = await f.Ready(); f.Target.Corrupt = true;
        await f.Service.ActAsync(j.Id, "start", j.Revision, default); j = await f.Run(j);
        Assert.Equal("Blocked", j.State); Assert.Equal("DESTINATION_HASH_MISMATCH", j.ErrorCode);
        Assert.Equal(f.From.Id, (await f.Db.FileEntries.SingleAsync()).StorageProviderId); Assert.Equal(0, f.Source.Deletes);
    }
    [Fact]
    public async Task CancelReleasesReservationsAndKeepsOriginal()
    {
        using var f = new Fixture(); var j = await f.Ready(); j = await f.Service.ActAsync(j.Id, "start", j.Revision, default);
        await f.Service.ProcessOneAsync(default); j = await f.Service.GetAsync(j.Id, default);
        await f.Service.ActAsync(j.Id, "cancel", j.Revision, default); j = await f.Run(j);
        Assert.Equal("Cancelled", j.State); Assert.True(f.Source.Objects.ContainsKey("source-object"));
        Assert.False((await f.Db.StorageProviders.SingleAsync(x => x.Id == f.From.Id)).MigrationReadOnly);
        Assert.Equal(0, (await f.Db.StorageProviders.SingleAsync(x => x.Id == f.To.Id)).MigrationReservedBytes);
    }
    [Fact]
    public async Task PartialCancellationCleansOnlyTenantsAlreadyMoved()
    {
        using var f = new Fixture(); var tenant = Guid.NewGuid(); var owner = Guid.NewGuid();
        var quota = new QuotaAllocation { TenantId = tenant, StorageProviderId = f.From.Id, OwnerKind = QuotaOwnerKind.Tenant,
            OwnerId = tenant, GrantedBytes = 100, UsedBytes = 3 }; quota.RootAllocationId = quota.Id;
        var file = new FileEntry { TenantId = tenant, OwnerId = owner, DriveOwnerId = owner, StorageProviderId = f.From.Id,
            StorageKey = "second-object", Name = "second.txt", SizeBytes = 3, QuotaAllocationId = quota.Id, Lifecycle = FileLifecycle.Active };
        f.Source.Objects["second-object"] = [4, 5, 6]; f.From.UsedCapacityBytes = 6;
        f.Db.QuotaAllocations.Add(quota); f.Db.FileEntries.Add(file);
        f.Db.FileContentVersions.Add(new FileContentVersion { TenantId = tenant, FileId = file.Id, ProviderId = f.From.Id,
            ObjectKey = file.StorageKey, SizeBytes = 3, ContentType = "application/octet-stream", ScanStatus = FileScanStatus.Clean });
        await f.Db.SaveChangesAsync();
        var j = await f.Ready(); await f.Service.ActAsync(j.Id, "start", j.Revision, default);
        for (var i = 0; i < 25; i++)
        {
            await f.Service.ProcessOneAsync(default); j = await f.Service.GetAsync(j.Id, default);
            if (j.CompletedTenants == 1) break;
        }
        Assert.Equal(1, j.CompletedTenants);
        await f.Service.ActAsync(j.Id, "cancel", j.Revision, default); j = await f.Run(j);
        Assert.Equal("Cancelled", j.State); Assert.Single(f.Target.Objects); Assert.Equal(2, f.Source.Objects.Count);
        var stored = await f.Db.StorageMigrationJobs.SingleAsync(); stored.CleanupAfter = DateTimeOffset.UtcNow.AddMinutes(-1); await f.Db.SaveChangesAsync();
        await f.Service.ActAsync(j.Id, "cleanup", j.Revision, default); j = await f.Run(j);
        Assert.Equal("CompletedPartial", j.State); Assert.Single(f.Source.Objects);
        var remaining = await f.Db.FileEntries.SingleAsync(x => x.StorageProviderId == f.From.Id);
        Assert.True(f.Source.Objects.ContainsKey(remaining.StorageKey));
        Assert.Equal(0, (await f.Db.StorageProviders.SingleAsync(x => x.Id == f.To.Id)).MigrationReservedGrantBytes);
    }
    [Fact]
    public async Task PreservesArchiveManifestSharesRetainedVersionsAndScanState()
    {
        using var f = new Fixture();
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        {
            zip.CreateEntry("Project/"); zip.CreateEntry("Project/empty/");
            using var stream = zip.CreateEntry("Project/note.txt", CompressionLevel.Fastest).Open(); stream.Write([1, 2, 3, 4]);
        }
        var bytes = buffer.ToArray(); f.Source.Objects["source-object"] = bytes; f.Source.Mimes["source-object"] = "application/zip";
        var file = await f.Db.FileEntries.SingleAsync(); file.ArchiveKind = "folder"; file.Name = "Project"; file.OriginalSizeBytes = 4;
        file.DocumentVersion = 2; file.SizeBytes = bytes.Length;
        var current = await f.Db.FileContentVersions.SingleAsync(); f.Db.FileContentVersions.Remove(current); await f.Db.SaveChangesAsync();
        current.DocumentVersion = 2; current.SizeBytes = bytes.Length; current.ContentType = "application/zip"; f.Db.FileContentVersions.Add(current);
        var old = new FileContentVersion { TenantId = f.Tenant, FileId = file.Id, ProviderId = f.From.Id, DocumentVersion = 1,
            ObjectKey = "old-version", SizeBytes = 2, RetainedStagingBytes = 2, ContentType = "application/octet-stream", ScanStatus = FileScanStatus.Pending };
        f.Source.Objects["old-version"] = [7, 8]; f.Db.FileContentVersions.Add(old);
        f.From.UsedCapacityBytes = bytes.Length; f.From.StagingUsedBytes = 2;
        var quota = await f.Db.QuotaAllocations.SingleAsync(); quota.GrantedBytes = 800; quota.UsedBytes = bytes.Length;
        var member = new ArchiveMember { TenantId = f.Tenant, PackageFileId = file.Id, DocumentVersion = 2,
            Path = "Project/note.txt", ParentPath = "Project", Name = "note.txt", SizeBytes = 4 };
        f.Db.ArchiveMembers.Add(member);
        var grant = new ResourceGrant { TenantId = f.Tenant, ResourceKind = ResourceKind.File, ResourceId = file.Id,
            PrincipalKind = PrincipalKind.User, PrincipalId = Guid.NewGuid(), Role = ResourceRole.Viewer };
        f.Db.ResourceGrants.Add(grant); await f.Db.SaveChangesAsync();
        var j = await f.Ready(); await f.Service.ActAsync(j.Id, "start", j.Revision, default); j = await f.Run(j);
        Assert.Equal("Migrated", j.State); file = await f.Db.FileEntries.SingleAsync();
        Assert.Equal(2, file.DocumentVersion); Assert.Equal("folder", file.ArchiveKind); Assert.Equal(4, file.OriginalSizeBytes);
        Assert.Equal(member.Id, (await f.Db.ArchiveMembers.SingleAsync()).Id); Assert.Equal(grant.Id, (await f.Db.ResourceGrants.SingleAsync()).Id);
        Assert.Equal(FileScanStatus.Pending, (await f.Db.FileContentVersions.SingleAsync(v => v.Id == old.Id)).ScanStatus);
        Assert.All(await f.Db.FileContentVersions.ToListAsync(), v => Assert.Equal(f.To.Id, v.ProviderId));
        Assert.Equal(bytes, f.Target.Objects[file.StorageKey]); Assert.Equal(2, f.Source.Objects.Count);
        Assert.Equal(2, (await f.Db.StorageProviders.SingleAsync(p => p.Id == f.To.Id)).StagingUsedBytes);
    }
    [Fact]
    public async Task DuplicateCreationAndRepeatedStartCannotDoubleReserve()
    {
        using var f = new Fixture();
        var first = await f.Service.CreateAsync(f.From.Id, f.To.Id, "same-request", default);
        var repeated = await f.Service.CreateAsync(f.From.Id, f.To.Id, "same-request", default);
        Assert.Equal(first.Id, repeated.Id); Assert.Single(await f.Db.StorageMigrationJobs.ToListAsync());
        await Assert.ThrowsAsync<StorageMigrationException>(() => f.Service.CreateAsync(f.To.Id, f.From.Id, "same-request", default));
        await f.Service.ActAsync(first.Id, "validate", first.Revision, default);
        for (var i = 0; i < 8; i++) await f.Service.ProcessOneAsync(default);
        var ready = await f.Service.GetAsync(first.Id, default); Assert.Equal("Ready", ready.State);
        await f.Service.ActAsync(first.Id, "start", ready.Revision, default);
        await Assert.ThrowsAsync<StorageMigrationException>(() => f.Service.ActAsync(first.Id, "start", ready.Revision, default));
        Assert.Equal(3, (await f.Db.StorageProviders.SingleAsync(x => x.Id == f.To.Id)).MigrationReservedBytes);
    }
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task CredentialRefreshMustPreserveAccountAndRoot(bool sameIdentity)
    {
        using var f = new Fixture(); var j = await f.Ready(); j = await f.Service.ActAsync(j.Id, "start", j.Revision, default);
        await f.Service.ActAsync(j.Id, "pause", j.Revision, default);
        var storage = new Mock<IStorageService>(); storage.Setup(x => x.GetProviderQuotaAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new StorageQuotaDto(1000, 3, 997));
        var factory = new Mock<IStorageServiceFactory>(); factory.Setup(x => x.CreateServiceFromRawConfig(StorageProviderType.GoogleDrive, It.IsAny<string>())).Returns(storage.Object);
        var encryption = new Mock<IAesEncryptionService>(); encryption.Setup(x => x.Encrypt(It.IsAny<string>())).Returns("renewed-encrypted-config");
        var endpoints = new Mock<IStorageMigrationEndpointFactory>(); endpoints.Setup(x => x.Create(It.IsAny<StorageProvider>())).Returns(sameIdentity ? f.Source : new Endpoint("different-account:different-root"));
        var handler = new CleanArchCqrs.Application.Features.SystemAdmin.Commands.UpdateStorageProvider.UpdateStorageProviderCommandHandler(f.Db, factory.Object, encryption.Object, endpoints.Object);
        var request = new CleanArchCqrs.Application.Features.SystemAdmin.Commands.UpdateStorageProvider.UpdateStorageProviderCommand(f.From.Id, null, "test-only-config");
        if (!sameIdentity)
        {
            await Assert.ThrowsAsync<StorageMigrationException>(() => handler.Handle(request, default));
            f.Db.ChangeTracker.Clear(); Assert.Equal("source-config", (await f.Db.StorageProviders.SingleAsync(x => x.Id == f.From.Id)).ConfigEncrypted);
        }
        else
        {
            await handler.Handle(request, default);
            var refreshed = await f.Service.GetAsync(j.Id, default); Assert.Equal("Paused", refreshed.State); Assert.True(refreshed.Maintenance);
            await f.Service.ActAsync(j.Id, "resume", refreshed.Revision, default);
        }
    }
    [Fact]
    public async Task RejectsUnauthorizedAndStalePreflight()
    {
        using (var f = new Fixture("TenantAdmin")) await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Service.CreateAsync(f.From.Id, f.To.Id, "request", default));
        using (var f = new Fixture())
        {
            var j = await f.Ready(); (await f.Db.QuotaAllocations.SingleAsync()).GrantedBytes++;
            await f.Db.SaveChangesAsync();
            await Assert.ThrowsAsync<StorageMigrationException>(() => f.Service.ActAsync(j.Id, "start", j.Revision, default));
        }
    }
}
