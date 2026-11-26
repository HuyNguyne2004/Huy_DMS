using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Application.Features.Quota;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.SystemAdmin.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Security;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Files;

/// <summary>
/// Kiểm thử hành vi hạn mức khi thay phiên bản file qua MultipartUploadService.
/// </summary>
public class MultipartReplaceQuotaTests
{
    private readonly Mock<ICurrentUserService> _currentUserMock = new();
    private readonly Mock<IStorageServiceFactory> _storageFactoryMock = new();
    private readonly Mock<IAuthorizationMutationCoordinator> _coordinatorMock = new();
    private readonly IConfiguration _configuration;

    public MultipartReplaceQuotaTests()
    {
        _configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();

        // Mặc định: coordinator thực thi action và trả về receipt thành công
        _coordinatorMock.Setup(c => c.ExecuteAsync(
                It.IsAny<MutationRequest>(), It.IsAny<Guid>(),
                It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .Returns<MutationRequest, Guid, Func<CancellationToken, Task>, CancellationToken>(
                async (req, uid, work, ct) =>
                {
                    await work(ct);
                    return new MutationReceipt(Guid.NewGuid(), 1, AuthorizationOperationStatus.Applied);
                });
    }

    // ────────────────────────────────────────────────────────────────────────
    // Helpers
    // ────────────────────────────────────────────────────────────────────────

    private MultipartUploadService BuildService(Infrastructure.Persistence.AppDbContext context)
    {
        var security = new FileReadFixture(context, _currentUserMock);
        var driveAccess = new DriveAccessService(_currentUserMock.Object, context, new Moq.Mock<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>().Object);
        var uploadAuth = new UploadAuthorization(context, security.Resolver, security.Snapshots,
            new FileAclQuery(context), security.Access, new AccessPolicyEvaluator(), driveAccess);
        var quota = new UploadQuota(context);
        // Coordinator mock thực thi action rồi lưu thay đổi (mô phỏng commit của coordinator thực)
        var coordinatorMock = new Mock<IAuthorizationMutationCoordinator>();
        coordinatorMock.Setup(c => c.ExecuteAsync(
                It.IsAny<MutationRequest>(), It.IsAny<Guid>(),
                It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .Returns<MutationRequest, Guid, Func<CancellationToken, Task>, CancellationToken>(
                async (req, uid, work, ct) =>
                {
                    await work(ct);
                    await context.SaveChangesAsync(ct);
                    return new MutationReceipt(Guid.NewGuid(), 1, AuthorizationOperationStatus.Applied);
                });
        return new MultipartUploadService(context, uploadAuth, quota, _storageFactoryMock.Object,
            coordinatorMock.Object, _configuration, driveAccess,
            new QuotaPlacementService(context, Mock.Of<IStorageProviderAlertMonitor>(), Mock.Of<IQuotaRehomeService>()), new ExternalFolderService(context));
    }

    /// <summary>
    /// Tạo dữ liệu cơ bản: provider (GoogleDrive), tenant, department, user, role, userQuota,
    /// allocation A (GoogleDrive, GrantedBytes=allocGranted, UsedBytes=allocUsed).
    /// </summary>
    private static (StorageProvider provider, Tenant tenant, Department dept, User user,
        QuotaAllocation allocA)
        Seed(Infrastructure.Persistence.AppDbContext ctx,
            long allocGranted = 1_000_000, long allocUsed = 0, long? userQuotaBytes = null)
    {
        var provider = new StorageProvider
        {
            Id = Guid.NewGuid(),
            Name = "Google-" + Guid.NewGuid().ToString("N")[..4],
            Type = StorageProviderType.GoogleDrive,
            TotalCapacityBytes = 10_000_000,
            IsActive = true,
            ConfigEncrypted = string.Empty
        };
        var tenant = new Tenant
        {
            Id = Guid.NewGuid(), Name = "Cty ABC", Code = "ABC" + Guid.NewGuid().ToString("N")[..3],
            StorageQuotaBytes = 10_000_000
        };
        var dept = new Department
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "IT", Code = "IT" + Guid.NewGuid().ToString("N")[..3],
            QuotaBytes = 5_000_000, IsActive = true
        };
        var user = new User(tenant.Id, dept.Id, $"u-{Guid.NewGuid():N}@example.test", "An", "Nguyen", null);
        var role = new Role { Id = Guid.NewGuid(), Name = "Employee" };
        var allocId = Guid.NewGuid();
        var allocA = new QuotaAllocation
        {
            Id = allocId, TenantId = tenant.Id,
            OwnerKind = QuotaOwnerKind.User, OwnerId = user.Id,
            StorageProviderId = provider.Id,
            RootAllocationId = allocId,
            GrantedBytes = allocGranted, UsedBytes = allocUsed
        };
        var userQuota = new UserStorageQuota
        {
            UserId = user.Id, QuotaBytes = userQuotaBytes ?? allocGranted, UsedBytes = allocUsed
        };
        ctx.StorageProviders.Add(provider);
        ctx.Tenants.Add(tenant);
        ctx.Departments.Add(dept);
        ctx.Users.Add(user);
        ctx.Roles.Add(role);
        ctx.UserRoles.Add(new UserRole { Id = Guid.NewGuid(), UserId = user.Id, RoleId = role.Id });
        ctx.QuotaAllocations.Add(allocA);
        ctx.UserStorageQuotas.Add(userQuota);
        return (provider, tenant, dept, user, allocA);
    }

    /// <summary>Thêm file entry + content version + external folder cho người dùng.</summary>
    private static (FileEntry file, FileContentVersion version) SeedFile(
        Infrastructure.Persistence.AppDbContext ctx,
        Tenant tenant, User user, Department dept, StorageProvider provider,
        QuotaAllocation alloc, long sizeBytes = 100)
    {
        var fileId = Guid.NewGuid();
        var storageKey = "objects/" + Guid.NewGuid().ToString("N");
        var file = new FileEntry
        {
            Id = fileId, TenantId = tenant.Id, OwnerId = user.Id,
            OwningDepartmentId = dept.Id, DepartmentId = dept.Id,
            StorageProviderId = provider.Id,
            DriveKind = DriveKind.Personal, DriveOwnerId = user.Id,
            QuotaAllocationId = alloc.Id,
            Name = "test.pdf", StorageKey = storageKey,
            ContentType = "application/octet-stream",
            SizeBytes = sizeBytes,
            Lifecycle = FileLifecycle.Active,
            DocumentVersion = 1,
        };
        var cv = new FileContentVersion
        {
            TenantId = tenant.Id, FileId = fileId, DocumentVersion = 1,
            ObjectKey = storageKey, ProviderId = provider.Id,
            ContentType = "application/octet-stream",
            SizeBytes = sizeBytes,
            Hash = string.Empty, ScanStatus = FileScanStatus.Clean
        };
        ctx.FileEntries.Add(file);
        ctx.FileContentVersions.Add(cv);
        // ExternalFolder cho personal drive của user trên provider
        if (!ctx.ExternalFolders.Any(ef =>
            ef.StorageProviderId == provider.Id && ef.NodeId == user.Id
            && ef.NodeKind == ExternalFolderNodeKind.UserRoot))
        {
            ctx.ExternalFolders.Add(new ExternalFolder
            {
                Id = Guid.NewGuid(), TenantId = tenant.Id, StorageProviderId = provider.Id,
                NodeKind = ExternalFolderNodeKind.UserRoot, NodeId = user.Id,
                ExternalFolderId = "ext-folder-user-root"
            });
        }
        return (file, cv);
    }

    private void SetupCurrentUser(User user, Tenant tenant, Department dept)
    {
        _currentUserMock.Setup(x => x.UserId).Returns(user.Id);
        _currentUserMock.Setup(x => x.TenantId).Returns(tenant.Id);
        _currentUserMock.Setup(x => x.DepartmentId).Returns(dept.Id);
        _currentUserMock.Setup(x => x.Role).Returns("Employee");
    }

    private Mock<IStorageService> SetupStorage(long headSizeBytes = 100, string contentType = "application/octet-stream")
    {
        var storageMock = new Mock<IStorageService>();
        storageMock.As<IRangeObjectStorage>();
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.BeginAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string?>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("upload-id-" + Guid.NewGuid().ToString("N")[..8]);
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.InspectAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MultipartObjectInfo(headSizeBytes, contentType));
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.AbortAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<IReadOnlyList<MultipartPart>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.GetProgressAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UploadProgress(headSizeBytes, Array.Empty<MultipartPart>(), true));
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.ResolveCompletedAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .Returns<string, string, long, CancellationToken>((key, uploadId, declaredSize, ct) =>
                Task.FromResult<ResolvedObject?>(new ResolvedObject(key, headSizeBytes, contentType, null)));
        _storageFactoryMock.Setup(f => f.CreateService(It.IsAny<StorageProvider>()))
            .Returns(storageMock.Object);
        return storageMock;
    }

    [Fact]
    public async Task TransparentReplacementUsesPhysicalZipMimeAndPublishesLogicalNamePendingScan()
    {
        using var ctx = TestDbContextFactory.Create();
        var (provider, tenant, dept, user, allocation) = Seed(ctx, allocGranted: 300_000, allocUsed: 100);
        var (file, _) = SeedFile(ctx, tenant, user, dept, provider, allocation, sizeBytes: 100);
        await ctx.SaveChangesAsync();
        SetupCurrentUser(user, tenant, dept);
        var storage = SetupStorage(60, "application/zip");
        var service = BuildService(ctx);
        var session = await service.BeginAsync(new BeginMultipartUploadCommand("replacement.txt", 60,
            null, file.Id, Guid.NewGuid().ToString("N"), ArchiveKind: "file"), default);
        storage.As<IMultipartObjectStorage>().Verify(x => x.BeginAsync(It.IsAny<string>(), "application/zip",
            It.IsAny<string?>(), It.IsAny<long>(), It.IsAny<CancellationToken>()), Times.Once);
        var sessionObj = await ctx.FileUploadSessions.IgnoreQueryFilters().SingleAsync(s => s.Id == session.SessionId);
        await service.CompleteAsync(new CompleteMultipartUploadCommand(session.SessionId, null, sessionObj.ObjectKey), default);
        var stored = await ctx.FileEntries.SingleAsync(x => x.Id == file.Id);
        Assert.Equal("replacement.txt", stored.Name);
        Assert.Equal("file", stored.ArchiveKind);
        Assert.Null(stored.OriginalSizeBytes);
        Assert.Equal("Pending", stored.ScanStatus);
        Assert.Equal(60, stored.SizeBytes);
        var version = await ctx.FileContentVersions.SingleAsync(x => x.FileId == file.Id && x.DocumentVersion == 2);
        Assert.Equal("application/zip", version.ContentType);
        Assert.Equal(FileScanStatus.Pending, version.ScanStatus);
        Assert.Empty(await ctx.ArchiveMembers.ToListAsync());
    }

    // ────────────────────────────────────────────────────────────────────────
    // Test 1: thay phiên bản chỉ đặt chỗ phần tăng thêm trên đúng alloc A
    // ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Replace_ReservesOnlyGrowthOnOriginalAllocation()
    {
        // File 100B trên alloc A (Google). Alloc B (OneDrive) rỗng, được tạo mới hơn (FIFO ưu tiên hơn).
        // Begin thay phiên bản 150B → session.QuotaAllocationId == A, A.UsedBytes tăng 50, B không đổi.
        using var ctx = TestDbContextFactory.Create();
        var (provider, tenant, dept, user, allocA) = Seed(ctx, allocGranted: 300_000, allocUsed: 100);
        var (file, _) = SeedFile(ctx, tenant, user, dept, provider, allocA, sizeBytes: 100);

        // Alloc B: nhà cung cấp OneDrive, rỗng, id mới hơn → FIFO ưu tiên hơn
        var providerB = new StorageProvider
        {
            Id = Guid.NewGuid(), Name = "OneDrive-" + Guid.NewGuid().ToString("N")[..4],
            Type = StorageProviderType.OneDrive, TotalCapacityBytes = 10_000_000, IsActive = true,
            ConfigEncrypted = string.Empty
        };
        var allocBId = Guid.NewGuid();
        var allocB = new QuotaAllocation
        {
            Id = allocBId, TenantId = tenant.Id,
            OwnerKind = QuotaOwnerKind.User, OwnerId = user.Id,
            StorageProviderId = providerB.Id,
            RootAllocationId = allocBId,
            GrantedBytes = 300_000, UsedBytes = 0
        };
        ctx.StorageProviders.Add(providerB);
        ctx.QuotaAllocations.Add(allocB);
        await ctx.SaveChangesAsync();

        SetupCurrentUser(user, tenant, dept);
        SetupStorage(headSizeBytes: 150);

        var svc = BuildService(ctx);
        var cmd = new BeginMultipartUploadCommand("file-v2.pdf", 150, null, file.Id,
            Guid.NewGuid().ToString("N"), DriveKind.Personal, ArchiveKind: "file");

        var session = await svc.BeginAsync(cmd, CancellationToken.None);

        // Alloc A được chọn (không phải B)
        var savedSession = await ctx.FileUploadSessions.IgnoreQueryFilters()
            .SingleAsync(s => s.Id == session.SessionId);
        savedSession.QuotaAllocationId.Should().Be(allocA.Id);

        // A.UsedBytes tăng 50 (= 150 − 100), B không đổi
        var freshA = await ctx.QuotaAllocations.IgnoreQueryFilters().SingleAsync(a => a.Id == allocA.Id);
        freshA.UsedBytes.Should().Be(150);

        var freshB = await ctx.QuotaAllocations.IgnoreQueryFilters().SingleAsync(a => a.Id == allocB.Id);
        freshB.UsedBytes.Should().Be(0);
    }

    // ────────────────────────────────────────────────────────────────────────
    // Test 2: thay thành phiên bản nhỏ hơn → Complete hoàn trả phần chênh lệch
    // ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Replace_Smaller_ReleasesDifferenceOnComplete()
    {
        // 100B → 60B: sau Complete A.UsedBytes giảm 40 so với trước Begin.
        using var ctx = TestDbContextFactory.Create();
        var (provider, tenant, dept, user, allocA) = Seed(ctx, allocGranted: 300_000, allocUsed: 100);
        var (file, _) = SeedFile(ctx, tenant, user, dept, provider, allocA, sizeBytes: 100);
        await ctx.SaveChangesAsync();

        SetupCurrentUser(user, tenant, dept);
        SetupStorage(headSizeBytes: 60, contentType: "application/zip");  // InspectAsync trả về 60B

        var svc = BuildService(ctx);
        var beginCmd = new BeginMultipartUploadCommand("file-v2.pdf", 60, null, file.Id,
            Guid.NewGuid().ToString("N"), DriveKind.Personal, ArchiveKind: "file");
        var session = await svc.BeginAsync(beginCmd, CancellationToken.None);

        // A.UsedBytes không đổi sau Begin (logicalReservation = max(0, 60-100) = 0)
        var afterBeginA = await ctx.QuotaAllocations.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(a => a.Id == allocA.Id);
        afterBeginA.UsedBytes.Should().Be(100);

        // Complete với ExternalCloudFileId (use server-resolved key)
        var sessionObj60 = await ctx.FileUploadSessions.IgnoreQueryFilters().SingleAsync(s => s.Id == session.SessionId);
        var completeCmd = new CompleteMultipartUploadCommand(session.SessionId, null, sessionObj60.ObjectKey);
        await svc.CompleteAsync(completeCmd, CancellationToken.None);

        // A.UsedBytes giảm 40 (100 - 40 = 60)
        var afterCompleteA = await ctx.QuotaAllocations.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(a => a.Id == allocA.Id);
        afterCompleteA.UsedBytes.Should().Be(60);
    }

    // ────────────────────────────────────────────────────────────────────────
    // Test 3: upload → thay → purge → tất cả bộ đếm về giá trị ban đầu
    // ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Replace_ThenPurge_RestoresAllCountersToPreUploadValues()
    {
        // Ghi bộ đếm ban đầu (A, UserStorageQuota, Tenant.StorageUsedBytes).
        // upload 100B → thay 150B → purge (release 150) → tất cả = giá trị ban đầu.
        using var ctx = TestDbContextFactory.Create();
        var (provider, tenant, dept, user, allocA) = Seed(ctx, allocGranted: 1_000_000, allocUsed: 0);

        // ExternalFolder cần cho BeginAsync
        ctx.ExternalFolders.Add(new ExternalFolder
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, StorageProviderId = provider.Id,
            NodeKind = ExternalFolderNodeKind.UserRoot, NodeId = user.Id,
            ExternalFolderId = "ext-root"
        });
        await ctx.SaveChangesAsync();

        SetupCurrentUser(user, tenant, dept);

        // ── Bước 1: Upload file mới 100B ────────────────────────────────────
        // Bộ đếm ban đầu: 0
        SetupStorage(headSizeBytes: 100, contentType: "application/zip");
        var svc1 = BuildService(ctx);
        var begin1 = await svc1.BeginAsync(
            new BeginMultipartUploadCommand("file.pdf", 100, null, null,
                Guid.NewGuid().ToString("N"), DriveKind.Personal, ArchiveKind: "file"),
            CancellationToken.None);
        var sess1 = await ctx.FileUploadSessions.IgnoreQueryFilters().SingleAsync(s => s.Id == begin1.SessionId);
        await svc1.CompleteAsync(
            new CompleteMultipartUploadCommand(begin1.SessionId, null, sess1.ObjectKey),
            CancellationToken.None);

        // Sau upload 100B: A.UsedBytes = 100
        var a1 = await ctx.QuotaAllocations.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(a => a.Id == allocA.Id);
        a1.UsedBytes.Should().Be(100);

        // Lấy file vừa tạo
        var file = await ctx.FileEntries.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(f => f.TenantId == tenant.Id && f.OwnerId == user.Id
                && f.Lifecycle == FileLifecycle.Active);

        // ── Bước 2: Thay phiên bản 150B ─────────────────────────────────────
        SetupStorage(headSizeBytes: 150, contentType: "application/zip");
        var svc2 = BuildService(ctx);
        var begin2 = await svc2.BeginAsync(
            new BeginMultipartUploadCommand("file-v2.pdf", 150, null, file.Id,
                Guid.NewGuid().ToString("N"), DriveKind.Personal, ArchiveKind: "file"),
            CancellationToken.None);
        var sess2 = await ctx.FileUploadSessions.IgnoreQueryFilters().SingleAsync(s => s.Id == begin2.SessionId);
        await svc2.CompleteAsync(
            new CompleteMultipartUploadCommand(begin2.SessionId, null, sess2.ObjectKey),
            CancellationToken.None);

        // Sau thay 150B: A.UsedBytes = 150
        var a2 = await ctx.QuotaAllocations.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(a => a.Id == allocA.Id);
        a2.UsedBytes.Should().Be(150);

        // ── Bước 3: Purge (mô phỏng bằng ReleaseAllocationAsync) ─────────────
        var quota = new UploadQuota(ctx);
        await quota.ReleaseAllocationAsync(allocA.Id, 150, CancellationToken.None);
        await ctx.SaveChangesAsync(); // flush in-memory entities to store

        // Tất cả về 0 = giá trị ban đầu
        var aFinal = await ctx.QuotaAllocations.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(a => a.Id == allocA.Id);
        aFinal.UsedBytes.Should().Be(0);

        var uqFinal = await ctx.UserStorageQuotas.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(q => q.UserId == user.Id);
        uqFinal.UsedBytes.Should().Be(0);

        var tFinal = await ctx.Tenants.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(t => t.Id == tenant.Id);
        tFinal.StorageUsedBytes.Should().Be(0);
    }

    // ────────────────────────────────────────────────────────────────────────
    // Test 4: chuỗi quota của file cũ đã đầy → lỗi ReplaceNoRoom, dù B còn chỗ
    // ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Replace_WhenOriginalChainFull_FailsWithReplaceNoRoom_EvenIfOtherProviderHasRoom()
    {
        // Alloc A: GrantedBytes=100, UsedBytes=100 (không còn chỗ).
        // Alloc B: rỗng, còn đầy chỗ.
        // Thay 100B→150B → logicalReservation=50 → reserve A thất bại → ném ReplaceNoRoom.
        using var ctx = TestDbContextFactory.Create();
        // allocA đầy (100/100), nhưng userQuotaBytes=1_000_000 → NOT locked toàn cục
        var (provider, tenant, dept, user, allocA) =
            Seed(ctx, allocGranted: 100, allocUsed: 100, userQuotaBytes: 1_000_000);
        var (file, _) = SeedFile(ctx, tenant, user, dept, provider, allocA, sizeBytes: 100);

        // Alloc B: có chỗ
        var providerB = new StorageProvider
        {
            Id = Guid.NewGuid(), Name = "OD-" + Guid.NewGuid().ToString("N")[..4],
            Type = StorageProviderType.OneDrive, TotalCapacityBytes = 1_000_000, IsActive = true,
            ConfigEncrypted = string.Empty
        };
        var bId = Guid.NewGuid();
        ctx.StorageProviders.Add(providerB);
        ctx.QuotaAllocations.Add(new QuotaAllocation
        {
            Id = bId, TenantId = tenant.Id,
            OwnerKind = QuotaOwnerKind.User, OwnerId = user.Id,
            StorageProviderId = providerB.Id, RootAllocationId = bId,
            GrantedBytes = 300_000, UsedBytes = 0
        });
        await ctx.SaveChangesAsync();

        SetupCurrentUser(user, tenant, dept);
        SetupStorage();

        var svc = BuildService(ctx);
        var act = () => svc.BeginAsync(
            new BeginMultipartUploadCommand("file-v2.pdf", 150, null, file.Id,
                Guid.NewGuid().ToString("N"), DriveKind.Personal, ArchiveKind: "file"),
            CancellationToken.None);

        await act.Should().ThrowAsync<UploadQuotaExceededException>()
            .Where(e => e.Message == QuotaMessages.ReplaceNoRoom);

        // Không có session nào được tạo
        var sessions = await ctx.FileUploadSessions.IgnoreQueryFilters().ToListAsync();
        sessions.Should().BeEmpty();
    }

    // ────────────────────────────────────────────────────────────────────────
    // Test 5: file chưa có phần dung lượng → lỗi ReplaceNoAllocation
    // ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Replace_FileWithoutAllocation_RejectedWithReplaceNoAllocation()
    {
        using var ctx = TestDbContextFactory.Create();
        var (provider, tenant, dept, user, allocA) = Seed(ctx, allocGranted: 300_000, allocUsed: 0);

        // File không có QuotaAllocationId
        var fileId = Guid.NewGuid();
        var storageKey = "objects/" + Guid.NewGuid().ToString("N");
        ctx.FileEntries.Add(new FileEntry
        {
            Id = fileId, TenantId = tenant.Id, OwnerId = user.Id,
            OwningDepartmentId = dept.Id, DepartmentId = dept.Id,
            StorageProviderId = provider.Id,
            DriveKind = DriveKind.Personal, DriveOwnerId = user.Id,
            QuotaAllocationId = null, // không có
            Name = "orphan.pdf", StorageKey = storageKey,
            ContentType = "application/octet-stream",
            SizeBytes = 100, Lifecycle = FileLifecycle.Active, DocumentVersion = 1
        });
        ctx.FileContentVersions.Add(new FileContentVersion
        {
            TenantId = tenant.Id, FileId = fileId, DocumentVersion = 1,
            ObjectKey = storageKey, ProviderId = provider.Id,
            ContentType = "application/octet-stream", SizeBytes = 100,
            Hash = string.Empty, ScanStatus = FileScanStatus.Clean
        });
        await ctx.SaveChangesAsync();

        SetupCurrentUser(user, tenant, dept);
        SetupStorage();

        var svc = BuildService(ctx);
        var act = () => svc.BeginAsync(
            new BeginMultipartUploadCommand("file-v2.pdf", 150, null, fileId,
                Guid.NewGuid().ToString("N"), DriveKind.Personal, ArchiveKind: "file"),
            CancellationToken.None);

        await act.Should().ThrowAsync<BusinessRuleException>()
            .Where(e => e.Message == QuotaMessages.ReplaceNoAllocation);
    }

    // ────────────────────────────────────────────────────────────────────────
    // Test 6: chủ file đã vượt hạn mức → lỗi Locked
    // ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Replace_WhenOwnerLocked_RejectedWithLocked()
    {
        // UserStorageQuota.UsedBytes >= QuotaBytes → IsUploadLockedAsync = true → ném Locked
        using var ctx = TestDbContextFactory.Create();
        // allocUsed == allocGranted → userQuota.UsedBytes == QuotaBytes → locked
        var (provider, tenant, dept, user, allocA) = Seed(ctx, allocGranted: 300_000, allocUsed: 300_000);
        var (file, _) = SeedFile(ctx, tenant, user, dept, provider, allocA, sizeBytes: 100);
        await ctx.SaveChangesAsync();

        SetupCurrentUser(user, tenant, dept);
        SetupStorage();

        var svc = BuildService(ctx);
        var act = () => svc.BeginAsync(
            new BeginMultipartUploadCommand("file-v2.pdf", 150, null, file.Id,
                Guid.NewGuid().ToString("N"), DriveKind.Personal, ArchiveKind: "file"),
            CancellationToken.None);

        await act.Should().ThrowAsync<UploadQuotaExceededException>()
            .Where(e => e.Message == QuotaMessages.Locked);
    }

    // ────────────────────────────────────────────────────────────────────────
    // Test 7: Abort trả đúng lượng QuotaReservedBytes về allocation
    // ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Abort_ReleasesQuotaReservedBytesFromAllocation()
    {
        // Thay 100B → 150B rồi Abort → A.UsedBytes về đúng 100.
        using var ctx = TestDbContextFactory.Create();
        var (provider, tenant, dept, user, allocA) = Seed(ctx, allocGranted: 300_000, allocUsed: 100);
        var (file, _) = SeedFile(ctx, tenant, user, dept, provider, allocA, sizeBytes: 100);
        await ctx.SaveChangesAsync();

        SetupCurrentUser(user, tenant, dept);
        SetupStorage(headSizeBytes: 150);

        var svc = BuildService(ctx);
        var beginCmd = new BeginMultipartUploadCommand("file-v2.pdf", 150, null, file.Id,
            Guid.NewGuid().ToString("N"), DriveKind.Personal, ArchiveKind: "file");
        var session = await svc.BeginAsync(beginCmd, CancellationToken.None);

        // Sau Begin: A.UsedBytes = 150 (100 + 50 logicalReservation)
        var afterBeginA = await ctx.QuotaAllocations.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(a => a.Id == allocA.Id);
        afterBeginA.UsedBytes.Should().Be(150);

        // Abort
        var aborted = await svc.AbortAsync(
            new AbortMultipartUploadCommand(session.SessionId), CancellationToken.None);
        aborted.Should().BeTrue();

        // A.UsedBytes về 100
        var afterAbortA = await ctx.QuotaAllocations.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(a => a.Id == allocA.Id);
        afterAbortA.UsedBytes.Should().Be(100);
    }
}
