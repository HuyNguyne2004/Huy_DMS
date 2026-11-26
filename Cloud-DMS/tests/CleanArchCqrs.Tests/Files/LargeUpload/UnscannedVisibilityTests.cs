using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models.Files;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Users.Queries.GetMyFiles;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Files.LargeUpload;

/// <summary>
/// Spec 6.3: scan-gate visibility tests — TooLargeToScan files appear in listing
/// but are denied on direct read and allowed only via CheckUnscannedDownloadAsync.
/// </summary>
public sealed class UnscannedVisibilityTests
{
    // ── Stubs ─────────────────────────────────────────────────────────────────

    private sealed class Snapshots : IAccessSnapshotStore
    {
        public AccessEvaluationInput Input = null!;
        public Task<AccessEvaluationInput> ReadAsync(ActorIdentity actor, AuthorizationTarget target, CancellationToken ct)
            => Task.FromResult(Input);
    }

    private sealed class Acl : IFileAclQuery
    {
        public Dictionary<Guid, CurrentFileAcl> Rows = new();
        public Task<CurrentFileAcl?> ResolveFolderAsync(FileAccessContext c, Guid id, DateTimeOffset now, CancellationToken ct)
            => throw new NotImplementedException();
        public Task<IReadOnlyDictionary<Guid, CurrentFileAcl>> ResolveManyAsync(FileAccessContext c, IReadOnlyCollection<Guid> ids, DateTimeOffset now, CancellationToken ct)
            => Task.FromResult<IReadOnlyDictionary<Guid, CurrentFileAcl>>(Rows);
        public Task<IQueryable<CleanArchCqrs.Domain.Entities.FileEntry>> ReadScopeAsync(FileAccessContext c, DateTimeOffset now, CancellationToken ct)
            => throw new NotImplementedException();
    }

    private static (Snapshots snaps, FileAccessContext context, Acl acl, FileAccessService svc)
        Build(FileScanStatus scanStatus, bool verifiedClean = false)
    {
        var tenant = Guid.NewGuid();
        var actor = new ActorIdentity(Guid.NewGuid(), Guid.NewGuid());
        var now = DateTimeOffset.UtcNow;
        var snaps = new Snapshots
        {
            Input = new AccessEvaluationInput(
                new(actor.UserId, tenant, null, true, 1, new HashSet<string>(), new HashSet<string> { "file.read" }),
                new(actor.SessionId, actor.UserId, true, now.AddHours(1), 1, true),
                null, Array.Empty<ShareGrant>(),
                new[] { new ScopeAccessSnapshot("global", 1, false, true) },
                true, now, "g", new("none", null))
            { Identity = new IdentityAccessSnapshot(Active: true, Ready: true, Version: 1) }
        };
        var context = new FileAccessContext(actor, tenant);
        var acl = new Acl();
        var id = Guid.NewGuid();
        acl.Rows[id] = new(new(id, tenant, null, actor.UserId, FileLifecycle.Active, 1),
            1, verifiedClean, Array.Empty<ShareGrant>(), "fp", scanStatus);
        var svc = new FileAccessService(snaps, acl, new AccessPolicyEvaluator());
        return (snaps, context, acl, svc);
    }

    // ── ReadScope includes TooLargeToScan (unit contract) ────────────────────

    [Fact]
    public async Task ReadScope_IncludesTooLargeToScan_InListing()
    {
        // CheckManyAsync (listing gate = CleanOrTooLargeToScan) must include TooLargeToScan
        var (_, context, acl, svc) = Build(FileScanStatus.TooLargeToScan, false);
        var ids = acl.Rows.Keys.ToArray();
        var grants = await svc.CheckManyAsync(context, ids, default);
        Assert.True(grants.ContainsKey(ids[0]), "TooLargeToScan file must appear in listing");
    }

    [Fact]
    public async Task Preview_TooLargeToScan_Denied()
    {
        // CheckAsync with FileRead (CleanOnly gate) must deny TooLargeToScan
        var (_, context, acl, svc) = Build(FileScanStatus.TooLargeToScan, false);
        var id = acl.Rows.Keys.First();
        var grant = await svc.CheckAsync(context, id, PermissionNames.FileRead, default);
        Assert.Null(grant);
    }

    [Fact]
    public async Task GetFileText_TooLargeToScan_Denied()
    {
        // Same check — text extraction also uses FileRead (CleanOnly gate)
        var (_, context, acl, svc) = Build(FileScanStatus.TooLargeToScan, false);
        var id = acl.Rows.Keys.First();
        var grant = await svc.CheckAsync(context, id, PermissionNames.FileRead, default);
        Assert.Null(grant);
    }

    [Fact]
    public async Task ReadAccess_TooLargeToScan_Denied()
    {
        // CheckAsync with FileRead (CleanOnly gate) must deny
        var (_, context, acl, svc) = Build(FileScanStatus.TooLargeToScan, false);
        var id = acl.Rows.Keys.First();
        var grant = await svc.CheckAsync(context, id, PermissionNames.FileRead, default);
        Assert.Null(grant);
    }

    [Fact]
    public async Task UnscannedDownload_TooLargeToScan_Allowed()
    {
        // CheckUnscannedDownloadAsync (TooLargeToScanOnly gate) must allow TooLargeToScan
        var (_, context, acl, svc) = Build(FileScanStatus.TooLargeToScan, false);
        var id = acl.Rows.Keys.First();
        var grant = await svc.CheckUnscannedDownloadAsync(context, id, default);
        Assert.NotNull(grant);
        Assert.Equal(FileScanGate.TooLargeToScanOnly, grant.Gate);
    }

    [Fact]
    public async Task UnscannedDownload_Clean_Denied()
    {
        // TooLargeToScanOnly gate must deny Clean files
        var (_, context, acl, svc) = Build(FileScanStatus.Clean, true);
        var id = acl.Rows.Keys.First();
        var grant = await svc.CheckUnscannedDownloadAsync(context, id, default);
        Assert.Null(grant);
    }

    [Fact]
    public async Task UnscannedDownload_Pending_Denied()
    {
        var (_, context, acl, svc) = Build(FileScanStatus.Pending, false);
        var id = acl.Rows.Keys.First();
        var grant = await svc.CheckUnscannedDownloadAsync(context, id, default);
        Assert.Null(grant);
    }

    [Fact]
    public async Task DriveChildren_Dto_HasScanStatus_TooLargeToScan()
    {
        // DriveChildrenReader must expose ScanStatus = "TooLargeToScan" in DriveFileDto
        using var db = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var ownerId = Guid.NewGuid();
        var tenant = new Tenant(tenantId, "T", "T1", 10_000_000);
        var owner = new User(tenantId, null, $"{ownerId:N}@t.test", "A", "B", null) { Id = ownerId };
        db.Tenants.Add(tenant);
        db.Users.Add(owner);

        var file = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            OwnerId = ownerId,
            DriveOwnerId = ownerId,
            DriveKind = DriveKind.Personal,
            Name = "bigfile.zip",
            SizeBytes = 200_000_000,
            Lifecycle = FileLifecycle.Active,
            ContentType = "application/zip",
            ScanStatus = "TooLargeToScan",
            DocumentVersion = 1
        };
        db.FileEntries.Add(file);

        var version = new FileContentVersion
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            FileId = file.Id,
            DocumentVersion = 1,
            ScanStatus = FileScanStatus.TooLargeToScan,
            ObjectKey = "k",
            SizeBytes = 200_000_000,
            ContentType = "application/zip"
        };
        db.FileContentVersions.Add(version);
        db.SaveChanges();

        var drive = new DriveRef(DriveKind.Personal, ownerId, tenantId, ownerId);
        var reader = new DriveChildrenReader(db);
        var result = await reader.ReadAsync(drive, null, default);

        Assert.True(result.IsSuccess);
        var dto = result.Value!.Files.SingleOrDefault(f => f.Id == file.Id);
        Assert.NotNull(dto);
        Assert.Equal("TooLargeToScan", dto.ScanStatus);
    }

    [Fact]
    public async Task AssertStillValid_KeepsGate_TooLargeToScan_DoesNotThrow()
    {
        // A grant issued with CleanOrTooLargeToScan gate must survive AssertStillValid
        var (_, context, acl, svc) = Build(FileScanStatus.TooLargeToScan, false);
        var ids = acl.Rows.Keys.ToArray();
        var grants = await svc.CheckManyAsync(context, ids, default);
        // Should not throw
        await svc.AssertStillValidAsync(context, grants.Values.ToArray(), default);
    }

    // ── Handler-level proof that ScanStatus is propagated to list DTOs ────────

    [Fact]
    public async Task GetMyFiles_TooLargeToScan_FileDto_HasCorrectScanStatus()
    {
        // Calls GetMyFilesQueryHandler; asserts UserFileItemDto.ScanStatus == "TooLargeToScan"
        using var db = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();

        var tenant = new Tenant(tenantId, "T2", "T2", 10_000_000);
        var user = new User(tenantId, null, $"{userId:N}@t.test", "A", "B", null) { Id = userId };
        db.Tenants.Add(tenant);
        db.Users.Add(user);

        var file = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            OwnerId = userId,
            DriveOwnerId = userId,
            DriveKind = DriveKind.Personal,
            Name = "huge.zip",
            SizeBytes = 300_000_000,
            Lifecycle = FileLifecycle.Active,
            ContentType = "application/zip",
            ScanStatus = "TooLargeToScan",
            DocumentVersion = 1
        };
        db.FileEntries.Add(file);
        db.SaveChanges();

        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(x => x.UserId).Returns(userId);
        currentUser.Setup(x => x.IsAuthenticated).Returns(true);

        var handler = new GetMyFilesQueryHandler(db, currentUser.Object);
        var result = await handler.Handle(new GetMyFilesQuery { Filter = "mine", PageSize = 50 }, default);

        Assert.True(result.IsSuccess);
        var dto = result.Value!.Items.SingleOrDefault(x => x.Id == file.Id);
        Assert.NotNull(dto);
        Assert.Equal("TooLargeToScan", dto.ScanStatus);
    }

    [Fact]
    public async Task GetSharedFiles_TooLargeToScan_FileDto_HasCorrectScanStatus()
    {
        // Calls GetSharedFilesQueryHandler; asserts SharedFileItemDto.ScanStatus == "TooLargeToScan"
        using var db = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var ownerId = Guid.NewGuid();
        var sharedWithId = Guid.NewGuid();

        var tenant = new Tenant(tenantId, "T3", "T3", 10_000_000);
        var owner = new User(tenantId, null, $"{ownerId:N}@t.test", "Own", "Er", null) { Id = ownerId };
        var sharedWith = new User(tenantId, null, $"{sharedWithId:N}@t.test", "Shared", "With", null) { Id = sharedWithId };
        db.Tenants.Add(tenant);
        db.Users.AddRange(owner, sharedWith);

        var file = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            OwnerId = ownerId,
            DriveOwnerId = ownerId,
            DriveKind = DriveKind.Personal,
            Name = "shared-huge.zip",
            SizeBytes = 300_000_000,
            Lifecycle = FileLifecycle.Active,
            ContentType = "application/zip",
            ScanStatus = "TooLargeToScan",
            DocumentVersion = 1
        };
        db.FileEntries.Add(file);

        // Create a FileShare to sharedWithId
        var share = new CleanArchCqrs.Domain.Entities.FileShare
        {
            Id = Guid.NewGuid(),
            FileEntryId = file.Id,
            SharedWithUserId = sharedWithId,
            CanRead = true,
            CanWrite = false,
            CanDelete = false,
            CreatedAt = DateTime.UtcNow
        };
        db.FileShares.Add(share);
        db.SaveChanges();

        var resolverMock = new Mock<IFileAccessContextResolver>();
        var actorIdentity = new ActorIdentity(sharedWithId, Guid.NewGuid());
        resolverMock.Setup(r => r.ResolveContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileAccessContext(actorIdentity, tenantId));

        var handler = new CleanArchCqrs.Application.Features.Files.Queries.GetSharedFiles.GetSharedFilesQueryHandler(db, resolverMock.Object);
        var result = await handler.Handle(
            new CleanArchCqrs.Application.Features.Files.Queries.GetSharedFiles.GetSharedFilesQuery { PageSize = 50 },
            default);

        Assert.True(result.IsSuccess);
        var dto = result.Value!.Items.SingleOrDefault(x => x.Id == file.Id);
        Assert.NotNull(dto);
        Assert.Equal("TooLargeToScan", dto.ScanStatus);
    }
}
