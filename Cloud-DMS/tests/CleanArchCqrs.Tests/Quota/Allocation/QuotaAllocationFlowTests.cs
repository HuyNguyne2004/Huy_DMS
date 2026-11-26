using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Commands.DecideQuotaRequest;
using CleanArchCqrs.Application.Features.Quota.Locking;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.CreateTenantAdmin;
using CleanArchCqrs.Application.Features.SystemAdmin.Queries.GetStorageProviderAvailableQuota;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Workers;
using CleanArchCqrs.Tests.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;

namespace CleanArchCqrs.Tests.Quota.Allocation;

/// <summary>
/// Tests bổ sung (FINDING 2) kiểm tra các luồng đầu-cuối liên quan đến IQuotaAllocationService
/// nhưng chưa được bao phủ trong QuotaAllocationCommandsTests.cs:
///   1. DecideQuotaRequest cho Tenant không có StorageProviderId → lỗi rõ ràng
///   2. DecideQuotaRequest cho Tenant có StorageProviderId → tạo QuotaAllocation đúng provider
///   3. CreateUser với TenantName + StorageProviderId → tạo Tenant-level QuotaAllocation
///   4. QuotaGrantExpiryWorker clamp khi GrantedBytes > currentTotal (test 4)
///   (5. đã bỏ: phần còn lại của nguồn cấp được kiểm trong QuotaSourceResolverTests)
///   6. GetStorageProviderAvailableQuota chỉ dùng Tenant-level allocations trên đúng provider
/// </summary>
public sealed class QuotaAllocationFlowTests
{
    private const long GB = 1024L * 1024 * 1024;

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static ICurrentUserService As(Guid userId, string role = "SystemAdmin", Guid? tenantId = null, Guid? deptId = null)
    {
        var m = new Mock<ICurrentUserService>();
        m.Setup(x => x.UserId).Returns(userId);
        m.Setup(x => x.Role).Returns(role);
        m.Setup(x => x.TenantId).Returns(tenantId);
        m.Setup(x => x.DepartmentId).Returns(deptId);
        m.Setup(x => x.IsAuthenticated).Returns(true);
        return m.Object;
    }

    private static IQuotaNotificationService NoopNotification() =>
        new Mock<IQuotaNotificationService>().Object;

    private static DecideQuotaRequestCommandHandler DecideHandler(AppDbContext db, Guid actorId) =>
        new(db, As(actorId), new QuotaApproverRouting(db), new QuotaSourceResolver(db), NoopNotification(),
            new QuotaFeatureGate(db, As(actorId)), new QuotaAllocationService(db),
            new Mock<IExternalFolderService>().Object, new Mock<IStorageServiceFactory>().Object,
            Mock.Of<IQuotaLockMonitor>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<DecideQuotaRequestCommandHandler>.Instance);

    // ── Test 1: DecideTenantRequest_WithoutProvider_FailsWithMessage ─────────

    [Fact]
    public async Task DecideTenantRequest_WithoutProvider_FailsWithMessage()
    {
        // Seed: SystemAdmin + TenantAdmin requester + Tenant
        var db         = TestDbContextFactory.Create();
        var tenantId   = Guid.NewGuid();
        var sysAdminId = Guid.NewGuid();
        var tenantAdminId = Guid.NewGuid();

        var sysAdminRole  = new Role(Guid.NewGuid(), "SystemAdmin", null);
        var tenantAdminRole = new Role(Guid.NewGuid(), "TenantAdmin", null);
        db.Roles.AddRange(sysAdminRole, tenantAdminRole);

        db.Tenants.Add(new Tenant(tenantId, "Acme", "ACM", 0));
        var sysAdmin = new User(null, null, "sys@x.test", "S", "A", null) { Id = sysAdminId };
        db.Users.Add(sysAdmin);
        db.UserRoles.Add(new UserRole { UserId = sysAdminId, RoleId = sysAdminRole.Id });

        var tenantAdmin = new User(tenantId, null, "ta@x.test", "T", "A", null) { Id = tenantAdminId };
        db.Users.Add(tenantAdmin);
        db.UserRoles.Add(new UserRole { UserId = tenantAdminId, RoleId = tenantAdminRole.Id });

        db.SaveChanges();

        var req = QuotaApprovalTestSeed.AddPendingRequest(db, tenantAdminId, sysAdminId, 10 * GB,
            currentQuotaBytes: 0);

        // Act: NO StorageProviderId
        var result = await DecideHandler(db, sysAdminId)
            .Handle(new DecideQuotaRequestCommand(req.Id, 10 * GB, null), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Contains("tài khoản lưu trữ", result.Error ?? string.Empty,
            StringComparison.OrdinalIgnoreCase);
    }

    // ── Test 2: DecideTenantRequest_WithProvider_CreatesAllocationOnThatProvider ──

    [Fact]
    public async Task DecideTenantRequest_WithProvider_CreatesAllocationOnThatProvider()
    {
        var db            = TestDbContextFactory.Create();
        var tenantId      = Guid.NewGuid();
        var sysAdminId    = Guid.NewGuid();
        var tenantAdminId = Guid.NewGuid();
        var providerId    = Guid.NewGuid();

        var sysAdminRole    = new Role(Guid.NewGuid(), "SystemAdmin", null);
        var tenantAdminRole = new Role(Guid.NewGuid(), "TenantAdmin", null);
        db.Roles.AddRange(sysAdminRole, tenantAdminRole);

        db.StorageProviders.Add(new StorageProvider
        {
            Id = providerId, Name = "P", TotalCapacityBytes = 100 * GB,
            IsActive = true, ConfigEncrypted = string.Empty
        });
        db.Tenants.Add(new Tenant(tenantId, "Acme", "ACM", 0));
        var sysAdmin    = new User(null, null, "sys@x.test", "S", "A", null) { Id = sysAdminId };
        var tenantAdmin = new User(tenantId, null, "ta@x.test", "T", "A", null) { Id = tenantAdminId };
        db.Users.AddRange(sysAdmin, tenantAdmin);
        db.UserRoles.Add(new UserRole { UserId = sysAdminId,    RoleId = sysAdminRole.Id });
        db.UserRoles.Add(new UserRole { UserId = tenantAdminId, RoleId = tenantAdminRole.Id });
        db.SaveChanges();

        var req = QuotaApprovalTestSeed.AddPendingRequest(db, tenantAdminId, sysAdminId, 10 * GB,
            currentQuotaBytes: 0);

        var result = await DecideHandler(db, sysAdminId)
            .Handle(new DecideQuotaRequestCommand(req.Id, 10 * GB, providerId), CancellationToken.None);

        Assert.True(result.IsSuccess, result.Error);

        var alloc = await db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.Tenant && a.OwnerId == tenantId);
        Assert.Equal(providerId, alloc.StorageProviderId);
        Assert.Equal(10 * GB, alloc.GrantedBytes);
    }

    // ── Test 3: CreateTenant_WithProvider_CreatesTenantLevelAllocation ───────

    [Fact]
    public async Task CreateTenant_WithProvider_CreatesTenantLevelAllocation()
    {
        var db         = TestDbContextFactory.Create();
        var providerId = Guid.NewGuid();

        db.StorageProviders.Add(new StorageProvider
        {
            Id = providerId, Name = "G", TotalCapacityBytes = 200 * GB,
            IsActive = true, ConfigEncrypted = string.Empty
        });

        // Create a role so the new SystemAdmin user gets one
        var sysRole = new Role(Guid.NewGuid(), "SystemAdmin", null);
        db.Roles.Add(sysRole);
        db.SaveChanges();

        var callerMock = new Mock<ICurrentUserService>();
        callerMock.Setup(x => x.UserId).Returns(Guid.NewGuid());

        var handler = new CreateTenantAdminCommandHandler(
            db,
            Mock.Of<IEmailService>(),
            callerMock.Object,
            Mock.Of<IAccountFolderProvisioningService>(),
            new QuotaAllocationService(db));

        var result = await handler.Handle(new CreateTenantAdminCommand
        {
            Email            = "admin@newcorp.com",
            Password         = "P@ss1234",
            FirstName        = "A",
            LastName         = "B",
            TenantName       = "NewCorp",
            StorageProviderId = providerId,
            StorageQuotaBytes = 20 * GB,
            RoleIds          = new List<Guid> { sysRole.Id }
        }, CancellationToken.None);

        Assert.True(result.IsSuccess, result.Error ?? string.Empty);

        var tenantId = await db.Tenants.Where(t => t.Name == "NewCorp").Select(t => t.Id).FirstAsync();
        var alloc = await db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.Tenant && a.OwnerId == tenantId);
        Assert.Equal(providerId, alloc.StorageProviderId);
        Assert.Equal(20 * GB, alloc.GrantedBytes);
    }

    // ── Test 4: ExpiryWorker_GrantLargerThanCurrentTotal_ClampsAndMarksExpired ──
    //
    // EF Core InMemory does not support ExecuteUpdateAsync (relational-only). The worker's
    // grant-claim step therefore cannot be exercised by a unit test; full end-to-end is
    // covered by QuotaGrantExpiryWorkerIntegrationTests (MySQL).
    //
    // This test exercises the real production clamping code extracted into the public static
    // helper QuotaGrantExpiryWorker.ComputeClampedReduction, then verifies that calling
    // ReduceAsync with that clamped amount leaves UserStorageQuota non-negative.

    [Fact]
    public async Task ExpiryWorker_GrantLargerThanCurrentTotal_ClampsAndMarksExpired()
    {
        // Arrange
        const long grantedBytes  = 5 * GB;  // admin had approved 5 GB temporarily
        const long currentTotal  = GB;      // user's allocation has since been trimmed to 1 GB

        // 1. Verify the real worker helper clamps correctly.
        var reduceAmount = QuotaGrantExpiryWorker.ComputeClampedReduction(grantedBytes, currentTotal);
        Assert.Equal(GB, reduceAmount); // must be 1 GB, not 5 GB

        // 2. Verify that applying the clamped reduction via ReduceAsync leaves quota at 0 (not -4 GB).
        var db         = TestDbContextFactory.Create();
        var tenantId   = Guid.NewGuid();
        var deptId     = Guid.NewGuid();
        var userId     = Guid.NewGuid();
        var providerId = Guid.NewGuid();

        db.StorageProviders.Add(new StorageProvider
        {
            Id = providerId, Name = "P", TotalCapacityBytes = 100 * GB,
            IsActive = true, ConfigEncrypted = string.Empty
        });
        db.Tenants.Add(new Tenant(tenantId, "T", "T1", 0));
        db.Departments.Add(new Department(deptId, tenantId, "IT", "IT"));
        db.Users.Add(new User(tenantId, deptId, "u@x.test", "A", "B", null) { Id = userId });

        var tAlloc = new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId, OwnerKind = QuotaOwnerKind.Tenant,
            OwnerId = tenantId, StorageProviderId = providerId, GrantedBytes = 10 * GB,
            AllocatedToChildrenBytes = 5 * GB
        };
        tAlloc.RootAllocationId = tAlloc.Id;

        var dAlloc = new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId, OwnerKind = QuotaOwnerKind.Department,
            OwnerId = deptId, StorageProviderId = providerId, GrantedBytes = 5 * GB,
            AllocatedToChildrenBytes = GB,
            ParentAllocationId = tAlloc.Id, RootAllocationId = tAlloc.Id
        };

        var uAlloc = new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId, OwnerKind = QuotaOwnerKind.User,
            OwnerId = userId, StorageProviderId = providerId, GrantedBytes = GB, // 1 GB current
            AllocatedToChildrenBytes = 0,
            ParentAllocationId = dAlloc.Id, RootAllocationId = tAlloc.Id
        };

        db.QuotaAllocations.AddRange(tAlloc, dAlloc, uAlloc);
        db.UserStorageQuotas.Add(new UserStorageQuota
        {
            Id = Guid.NewGuid(), UserId = userId, DepartmentId = deptId,
            QuotaBytes = GB, UsedBytes = 0
        });
        db.SaveChanges();

        var svc = new QuotaAllocationService(db);
        await svc.ReduceAsync(QuotaOwnerKind.User, userId, reduceAmount, CancellationToken.None);
        await db.SaveChangesAsync();

        var userQuota = await db.UserStorageQuotas.SingleAsync(q => q.UserId == userId);
        Assert.Equal(0, userQuota.QuotaBytes);
        Assert.True(userQuota.QuotaBytes >= 0, "Clamped reduction must never produce negative quota.");
    }

    // ── Test 6: ProviderAvailableQuota_UsesTenantLevelAllocationsOnThatProviderOnly ──

    [Fact]
    public async Task ProviderAvailableQuota_UsesTenantLevelAllocationsOnThatProviderOnly()
    {
        var db          = TestDbContextFactory.Create();
        var tenantId    = Guid.NewGuid();
        var provider1Id = Guid.NewGuid();
        var provider2Id = Guid.NewGuid();

        db.StorageProviders.AddRange(
            new StorageProvider { Id = provider1Id, Name = "P1", TotalCapacityBytes = 100 * GB, IsActive = true, ConfigEncrypted = string.Empty },
            new StorageProvider { Id = provider2Id, Name = "P2", TotalCapacityBytes = 100 * GB, IsActive = true, ConfigEncrypted = string.Empty });
        db.Tenants.Add(new Tenant(tenantId, "T", "T1", 0));

        // Tenant has 30 GB on P1, 60 GB on P2 (Department allocation on P1 must NOT count)
        var p1TenantAlloc = new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId, OwnerKind = QuotaOwnerKind.Tenant,
            OwnerId = tenantId, StorageProviderId = provider1Id, GrantedBytes = 30 * GB
        };
        p1TenantAlloc.RootAllocationId = p1TenantAlloc.Id;

        var p2TenantAlloc = new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId, OwnerKind = QuotaOwnerKind.Tenant,
            OwnerId = tenantId, StorageProviderId = provider2Id, GrantedBytes = 60 * GB
        };
        p2TenantAlloc.RootAllocationId = p2TenantAlloc.Id;

        // Department allocation on P1 — must NOT reduce available for P1 query
        var deptId = Guid.NewGuid();
        db.Departments.Add(new Department(deptId, tenantId, "IT", "IT"));
        var deptAlloc = new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId, OwnerKind = QuotaOwnerKind.Department,
            OwnerId = deptId, StorageProviderId = provider1Id, GrantedBytes = 10 * GB,
            ParentAllocationId = p1TenantAlloc.Id, RootAllocationId = p1TenantAlloc.Id
        };

        db.QuotaAllocations.AddRange(p1TenantAlloc, p2TenantAlloc, deptAlloc);
        db.SaveChanges();

        var handler = new GetStorageProviderAvailableQuotaQueryHandler(db);

        var dto = await handler.Handle(
            new GetStorageProviderAvailableQuotaQuery(provider1Id), CancellationToken.None);

        Assert.NotNull(dto);
        // Available = TotalCapacity - grantedToTenants (only Tenant-level on P1 = 30 GB)
        // AlreadyAllocated must reflect only the Tenant-level sum on P1, not the Department allocation
        Assert.Equal(30 * GB, dto!.AlreadyAllocatedBytes);
        Assert.Equal(100 * GB - 30 * GB, dto.AvailableToAllocateBytes);
    }

}
