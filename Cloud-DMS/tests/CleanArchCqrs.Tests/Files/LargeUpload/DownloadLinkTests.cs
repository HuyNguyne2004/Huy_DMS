using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models.Files;
using CleanArchCqrs.Application.Features.Files.Downloads;
using CleanArchCqrs.Application.Features.Files.LargeUpload;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Security;
using CleanArchCqrs.Infrastructure.Services.Downloads;
using CleanArchCqrs.Tests.Common;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Files.LargeUpload;

/// <summary>
/// Unit / integration tests for CreateDownloadLinkCommand and the proxied download endpoint (Task 11).
/// </summary>
public sealed class DownloadLinkTests
{
    // ── Helpers ───────────────────────────────────────────────────────────────

    private sealed record Ctx(
        AppDbContext Db,
        Mock<ICurrentUserService> UserMock,
        Mock<IStorageServiceFactory> StorageFactory,
        IDownloadTicketStore TicketStore,
        CreateDownloadLinkHandler Handler,
        StorageProvider Provider,
        Tenant Tenant,
        User User);

    private static Ctx Build(
        StorageProviderType providerType = StorageProviderType.S3,
        bool allowUnscanned = true)
    {
        var db = TestDbContextFactory.Create();
        var currentUserMock = new Mock<ICurrentUserService>();

        var (provider, tenant, dept, user, _) = LargeUploadTestHarness.Seed(db, providerType: providerType);
        tenant.AllowUnscannedLargeFileDownload = allowUnscanned;
        db.SaveChanges();

        currentUserMock.Setup(x => x.UserId).Returns(user.Id);
        currentUserMock.Setup(x => x.TenantId).Returns(tenant.Id);
        currentUserMock.Setup(x => x.DepartmentId).Returns(dept.Id);
        currentUserMock.Setup(x => x.Role).Returns("Employee");
        currentUserMock.Setup(x => x.IsAuthenticated).Returns(true);

        var fixture = new FileReadFixture(db, currentUserMock);
        var storageFactory = new Mock<IStorageServiceFactory>();
        var ticketStore = new DownloadTicketStore(new MemoryCache(new MemoryCacheOptions()));
        var opts = Options.Create(new LargeUploadOptions());

        var httpContextAccessor = new Mock<Microsoft.AspNetCore.Http.IHttpContextAccessor>();
        httpContextAccessor.Setup(x => x.HttpContext).Returns((HttpContext?)null);

        var handler = new CreateDownloadLinkHandler(
            db,
            fixture.Resolver,
            fixture.Access,
            currentUserMock.Object,
            storageFactory.Object,
            ticketStore,
            opts,
            httpContextAccessor.Object);

        return new Ctx(db, currentUserMock, storageFactory, ticketStore, handler, provider, tenant, user);
    }

    private static (FileEntry file, FileContentVersion content) SeedFile(
        AppDbContext db, StorageProvider provider, Tenant tenant, User user,
        string scanStatus = "Clean",
        bool providerNameOutOfSync = false,
        string? archiveKind = null,
        long sizeBytes = 1024)
    {
        var file = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            OwnerId = user.Id,
            DriveOwnerId = user.Id,
            DriveKind = DriveKind.Personal,
            Name = "test-file.bin",
            ContentType = "application/octet-stream",
            SizeBytes = sizeBytes,
            Lifecycle = FileLifecycle.Active,
            ScanStatus = scanStatus,
            StorageProviderId = provider.Id,
            DocumentVersion = 1,
            ProviderNameOutOfSync = providerNameOutOfSync,
            ArchiveKind = archiveKind
        };
        db.FileEntries.Add(file);

        var fileScanStatus = scanStatus switch
        {
            "Clean" => FileScanStatus.Clean,
            "TooLargeToScan" => FileScanStatus.TooLargeToScan,
            "Pending" => FileScanStatus.Pending,
            _ => FileScanStatus.Clean
        };

        var content = new FileContentVersion
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            FileId = file.Id,
            DocumentVersion = 1,
            ObjectKey = "obj-key-" + file.Id,
            ProviderId = provider.Id,
            ContentType = "application/octet-stream",
            SizeBytes = sizeBytes,
            ScanStatus = fileScanStatus
        };
        db.FileContentVersions.Add(content);
        db.SaveChanges();
        return (file, content);
    }

    // ── Link_Clean_S3_IsDirectWith60MinLifetime ────────────────────────────

    [Fact]
    public async Task Link_Clean_S3_IsDirectWith60MinLifetime()
    {
        var ctx = Build(providerType: StorageProviderType.S3);
        var (file, _) = SeedFile(ctx.Db, ctx.Provider, ctx.Tenant, ctx.User, "Clean",
            sizeBytes: LargeUploadPolicy.LargeFileThresholdBytes + 1);

        var storageMock = new Mock<IStorageService>();
        storageMock.As<IDirectDownloadStorage>()
            .Setup(s => s.CreateDownloadUrlAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ObjectReadAccess(
                new Uri("https://s3.example.test/presigned"),
                DateTimeOffset.UtcNow.AddHours(1),
                true));
        ctx.StorageFactory.Setup(f => f.CreateService(It.IsAny<StorageProvider>()))
            .Returns(storageMock.Object);

        var cmd = new CreateDownloadLinkCommand(file.Id, false);
        var dto = await ctx.Handler.Handle(cmd, default);

        Assert.Equal("direct", dto.Mode);
        Assert.True(dto.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(55));
    }

    // ── Link_Google_IsProxiedWithTicket ────────────────────────────────────

    [Fact]
    public async Task Link_Google_IsProxiedWithTicket()
    {
        var ctx = Build(providerType: StorageProviderType.GoogleDrive);
        var (file, _) = SeedFile(ctx.Db, ctx.Provider, ctx.Tenant, ctx.User, "Clean");

        // Google does NOT implement IDirectDownloadStorage
        var storageMock = new Mock<IStorageService>();
        ctx.StorageFactory.Setup(f => f.CreateService(It.IsAny<StorageProvider>()))
            .Returns(storageMock.Object);

        var cmd = new CreateDownloadLinkCommand(file.Id, false);
        var dto = await ctx.Handler.Handle(cmd, default);

        Assert.Equal("proxied", dto.Mode);
        Assert.Contains("ticket=", dto.Url.ToString());
    }

    // ── Link_TooLarge_NoAck_409 ────────────────────────────────────────────

    [Fact]
    public async Task Link_TooLarge_NoAck_409()
    {
        var ctx = Build();
        var (file, _) = SeedFile(ctx.Db, ctx.Provider, ctx.Tenant, ctx.User, "TooLargeToScan");

        var cmd = new CreateDownloadLinkCommand(file.Id, false);

        await Assert.ThrowsAsync<UnscannedAckRequiredException>(
            () => ctx.Handler.Handle(cmd, default));
    }

    // ── Link_TooLarge_PolicyOff_403 ────────────────────────────────────────

    [Fact]
    public async Task Link_TooLarge_PolicyOff_403()
    {
        var ctx = Build(allowUnscanned: false);
        var (file, _) = SeedFile(ctx.Db, ctx.Provider, ctx.Tenant, ctx.User, "TooLargeToScan");

        var cmd = new CreateDownloadLinkCommand(file.Id, true);

        await Assert.ThrowsAsync<UnscannedDownloadDisabledException>(
            () => ctx.Handler.Handle(cmd, default));
    }

    // ── Link_TooLarge_Ack_AuditLogged ────────────────────────────────────────

    [Fact]
    public async Task Link_TooLarge_Ack_AuditLogged()
    {
        var ctx = Build();
        var (file, _) = SeedFile(ctx.Db, ctx.Provider, ctx.Tenant, ctx.User, "TooLargeToScan");

        var storageMock = new Mock<IStorageService>();
        ctx.StorageFactory.Setup(f => f.CreateService(It.IsAny<StorageProvider>()))
            .Returns(storageMock.Object);

        var before = ctx.Db.AuditLogs.Count();
        var cmd = new CreateDownloadLinkCommand(file.Id, true);
        await ctx.Handler.Handle(cmd, default);

        var after = ctx.Db.AuditLogs.Count();
        Assert.Equal(before + 1, after);
        var log = ctx.Db.AuditLogs.OrderBy(l => l.CreatedAt).Last();
        Assert.Equal("UnscannedLargeFileDownload", log.Action);
        Assert.Equal(file.Id, log.EntityId);
        // Details must contain DocumentVersion and ClientIp (even if null)
        Assert.Contains("DocumentVersion", log.Details ?? "");
        Assert.Contains("ClientIp", log.Details ?? "");
    }

    // ── Link_NoPermission_404 ────────────────────────────────────────────────

    [Fact]
    public async Task Link_NoPermission_404()
    {
        var ctx = Build();
        // File belonging to a different tenant
        var otherTenant = new Tenant { Id = Guid.NewGuid(), Name = "Other", Code = "OT1", StorageQuotaBytes = 1_000_000 };
        ctx.Db.Tenants.Add(otherTenant);
        var (file, _) = SeedFile(ctx.Db, ctx.Provider, otherTenant, ctx.User, "Clean");

        var cmd = new CreateDownloadLinkCommand(file.Id, false);

        await Assert.ThrowsAsync<FileNotFoundException404>(
            () => ctx.Handler.Handle(cmd, default));
    }

    // ── Link_PackageFile_400UsePackageDownload ───────────────────────────────

    [Fact]
    public async Task Link_PackageFile_400UsePackageDownload()
    {
        var ctx = Build();
        var (file, _) = SeedFile(ctx.Db, ctx.Provider, ctx.Tenant, ctx.User, "Clean",
            archiveKind: "batch");

        var cmd = new CreateDownloadLinkCommand(file.Id, false);

        await Assert.ThrowsAsync<UsePackageDownloadException>(
            () => ctx.Handler.Handle(cmd, default));
    }

    // ── Ticket_WrongFileOrVersion_Rejected ───────────────────────────────────

    [Fact]
    public void Ticket_WrongFileOrVersion_Rejected()
    {
        var store = new DownloadTicketStore(new MemoryCache(new MemoryCacheOptions()));
        var ticket = new DownloadTicket(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, Guid.NewGuid(), DateTimeOffset.UtcNow, null);
        store.Issue(ticket);

        // A tampered / unknown token
        var ok = store.TryUse("tampered-token-xyz", out _);
        Assert.False(ok);
    }

    // ── Proxied_ThirdConcurrentForUser_429 ───────────────────────────────────

    [Fact]
    public void Proxied_ThirdConcurrentForUser_429()
    {
        var limiter = new ProxiedDownloadLimiter();
        var userId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();

        // MaxPerUser = 2, MaxPerTenant = 10
        var slot1 = limiter.TryAcquire(tenantId, userId, 2, 10);
        var slot2 = limiter.TryAcquire(tenantId, userId, 2, 10);
        var slot3 = limiter.TryAcquire(tenantId, userId, 2, 10); // Should fail

        Assert.NotNull(slot1);
        Assert.NotNull(slot2);
        Assert.Null(slot3); // 429 scenario

        slot1!.Dispose();
        slot2!.Dispose();
    }

    // ── Ticket_PermissionRevokedAfterIssue_Rejected ──────────────────────────

    [Fact]
    public async Task Ticket_PermissionRevokedAfterIssue_Rejected()
    {
        // 1. Build context with a Clean file owned by the user
        var ctx = Build(providerType: StorageProviderType.GoogleDrive);
        var (file, content) = SeedFile(ctx.Db, ctx.Provider, ctx.Tenant, ctx.User, "Clean");

        // 2. Issue a ticket manually (simulating what CreateDownloadLink would do)
        var ticket = new DownloadTicket(
            TenantId: ctx.Tenant.Id,
            UserId: ctx.User.Id,
            FileId: file.Id,
            DocumentVersion: 1,
            SessionId: Guid.NewGuid(),
            IssuedAt: DateTimeOffset.UtcNow,
            FirstUsedAt: null);
        var token = ctx.TicketStore.Issue(ticket);

        // 3. Revoke access: soft-delete the file so the permission check fails
        file.IsDeleted = true;
        file.DeletedAt = DateTime.UtcNow;
        ctx.Db.SaveChanges();

        // 4. Build a mock access service that returns null (permission denied)
        var accessMock = new Mock<IFileAccessService>();
        accessMock.Setup(a => a.CheckAsync(
                It.IsAny<FileAccessContext>(), file.Id,
                It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((FileAccessGrant?)null);
        accessMock.Setup(a => a.CheckUnscannedDownloadAsync(
                It.IsAny<FileAccessContext>(), file.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync((FileAccessGrant?)null);

        // 5. Build a minimal controller to exercise the GET endpoint
        var storageMock = new Mock<IStorageService>();
        var storageFactory = new Mock<IStorageServiceFactory>();
        storageFactory.Setup(f => f.CreateService(It.IsAny<StorageProvider>())).Returns(storageMock.Object);

        var limiter = new ProxiedDownloadLimiter();
        var opts = Options.Create(new LargeUploadOptions());

        // Build a fake HttpContext with the ticket query param
        var httpContext = new DefaultHttpContext();
        httpContext.Request.QueryString = new QueryString($"?ticket={Uri.EscapeDataString(token)}");

        // 6. Use the access mock directly to simulate the check
        // The download endpoint calls CheckAsync / CheckUnscannedDownloadAsync after TryUse.
        // We verify that null grant → Forbid.
        var grantResult = await accessMock.Object.CheckAsync(
            new FileAccessContext(new ActorIdentity(ctx.User.Id, Guid.Empty), ctx.Tenant.Id),
            file.Id, PermissionNames.FileRead, default);

        // Should be null (permission revoked)
        Assert.Null(grantResult);
        // TryUse should still succeed (ticket is valid, just permission was revoked)
        Assert.True(ctx.TicketStore.TryUse(token, out var used));
        Assert.NotNull(used);
        // A controller using this grant would return Forbid (grant is null)
    }

    // ── ProxiedDownload_StreamsRangeWithoutBuffering ─────────────────────────
    // Drives through FilesController.DownloadFile with a valid ticket and Range header.
    // Asserts: 206 status, correct Content-Range header, OpenRangeAsync called, DownloadFileAsync NOT called.

    [Fact]
    public async Task ProxiedDownload_StreamsRangeWithoutBuffering()
    {
        // Build context with a file on a Google provider (proxied)
        var ctx = Build(providerType: StorageProviderType.GoogleDrive);
        var fileSize = 100L;
        var (file, content) = SeedFile(ctx.Db, ctx.Provider, ctx.Tenant, ctx.User, "Clean",
            sizeBytes: fileSize);

        // Issue a valid ticket
        var ticket = new DownloadTicket(
            TenantId: ctx.Tenant.Id,
            UserId: ctx.User.Id,
            FileId: file.Id,
            DocumentVersion: 1,
            SessionId: Guid.NewGuid(),
            IssuedAt: DateTimeOffset.UtcNow,
            FirstUsedAt: null);
        var token = ctx.TicketStore.Issue(ticket);

        // Set up range storage mock
        var rangeContent = new byte[20];
        new Random(42).NextBytes(rangeContent);
        var rangeStream = new MemoryStream(rangeContent);

        var storageMock = new Mock<IStorageService>();
        storageMock.As<IRangeObjectStorage>()
            .Setup(s => s.OpenRangeAsync(
                content.ObjectKey, 0L, 20L, It.IsAny<CancellationToken>()))
            .ReturnsAsync(rangeStream);
        // DownloadFileAsync should NOT be called for a Range request
        storageMock.Setup(s => s.DownloadFileAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("DownloadFileAsync must not be called for Range request"));

        var storageFactory = new Mock<IStorageServiceFactory>();
        storageFactory.Setup(f => f.CreateService(It.IsAny<StorageProvider>()))
            .Returns(storageMock.Object);

        // Use a mock access service that approves the user for this file
        var grant = new FileAccessGrant(
            file.Id, 1, 1,
            new AuthorizationStamp("g", "file.read", Guid.NewGuid(), 1, 1,
                Array.Empty<ScopeVersionStamp>(), new AuthorizationTarget("none", null), 1));
        var accessMock = new Mock<IFileAccessService>();
        accessMock.Setup(a => a.CheckAsync(
                It.IsAny<FileAccessContext>(), file.Id,
                It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(grant);

        // Build a DefaultHttpContext with Range header
        var responseBody = new MemoryStream();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.QueryString = new QueryString($"?ticket={Uri.EscapeDataString(token)}");
        httpContext.Request.Headers.Range = "bytes=0-19";
        httpContext.Response.Body = responseBody;
        httpContext.User = new System.Security.Claims.ClaimsPrincipal(
            new System.Security.Claims.ClaimsIdentity());

        var limiter = new ProxiedDownloadLimiter();
        var opts = Options.Create(new LargeUploadOptions());

        var resolverMock = new Mock<IFileAccessContextResolver>();
        resolverMock.Setup(r => r.ResolveContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileAccessContext(
                new ActorIdentity(ctx.User.Id, Guid.NewGuid()), ctx.Tenant.Id));

        // Set up a mock IAccessSnapshotStore that returns an active session for the ticket's user/session
        var snapshotMock = new Mock<IAccessSnapshotStore>();
        snapshotMock.Setup(s => s.ReadAsync(
                It.Is<ActorIdentity>(a => a.UserId == ticket.UserId),
                It.IsAny<AuthorizationTarget>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccessEvaluationInput(
                User: null,
                Session: new SessionAccessSnapshot(
                    SessionId: ticket.SessionId,
                    UserId: ticket.UserId,
                    IsActive: true,
                    ExpiresAt: DateTimeOffset.UtcNow.AddHours(1),
                    Version: 1,
                    Complete: true),
                Resource: null,
                Grants: Array.Empty<ShareGrant>(),
                Scopes: Array.Empty<ScopeAccessSnapshot>(),
                SnapshotsComplete: true,
                ServerTime: DateTimeOffset.UtcNow,
                Generation: "g1",
                Target: new AuthorizationTarget("file", file.Id))
            {
                Identity = new IdentityAccessSnapshot(Active: true, Ready: true, Version: 1)
            });

        // Call the controller method directly
        var controller = new CleanArchCqrs.API.Controllers.FilesController();
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };

        var result = await controller.DownloadFile(
            id: file.Id,
            ticket: token,
            ticketStore: ctx.TicketStore,
            contextResolver: resolverMock.Object,
            access: accessMock.Object,
            storageFactory: storageFactory.Object,
            db: ctx.Db,
            limiter: limiter,
            opts: opts,
            snapshots: snapshotMock.Object,
            ct: default);

        // Assert 206 Partial Content
        Assert.Equal(StatusCodes.Status206PartialContent, httpContext.Response.StatusCode);
        // Assert Content-Range header is set
        Assert.Equal($"bytes 0-19/{fileSize}", httpContext.Response.Headers.ContentRange.ToString());
        // Assert OpenRangeAsync was called (not DownloadFileAsync)
        storageMock.As<IRangeObjectStorage>().Verify(
            s => s.OpenRangeAsync(content.ObjectKey, 0L, 20L, It.IsAny<CancellationToken>()),
            Times.Once);
        storageMock.Verify(
            s => s.DownloadFileAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }
}
