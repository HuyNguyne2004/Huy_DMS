using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Application.Features.Quota;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.SystemAdmin.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Quota.Allocation;

public class QuotaPlacementServiceTests
{
    private static StorageProvider MakeProvider(bool isActive = true) => new StorageProvider
    {
        Id = Guid.NewGuid(),
        Name = "TestProvider",
        Type = StorageProviderType.Local,
        IsActive = isActive,
        TotalCapacityBytes = 100L * 1024 * 1024 * 1024,
        UsedCapacityBytes = 0
    };

    private static Tenant MakeTenant(StorageProvider provider, long quotaBytes = 20L * 1024 * 1024 * 1024) => new Tenant
    {
        Id = Guid.NewGuid(),
        Name = "Tenant",
        Code = "T1",
        StorageQuotaBytes = quotaBytes,
        StorageUsedBytes = 0
    };

    private static Department MakeDepartment(Guid tenantId, long quotaBytes = 10L * 1024 * 1024 * 1024) => new Department
    {
        Id = Guid.NewGuid(),
        TenantId = tenantId,
        Name = "Dept",
        Code = "D1",
        QuotaBytes = quotaBytes,
        UsedBytes = 0,
        IsActive = true
    };

    private static User MakeUser(Guid tenantId, Guid? departmentId) =>
        new User(tenantId, departmentId, "user@test.com", "Test", "User", null);

    private static UserStorageQuota MakeUserQuota(Guid userId, long quotaBytes, long usedBytes = 0) =>
        new UserStorageQuota { Id = Guid.NewGuid(), UserId = userId, QuotaBytes = quotaBytes, UsedBytes = usedBytes };

    private static QuotaAllocation MakeTenantAlloc(Guid tenantId, Guid providerId, long granted, long used = 0)
    {
        var id = Guid.NewGuid();
        return new QuotaAllocation
        {
            Id = id, TenantId = tenantId, OwnerKind = QuotaOwnerKind.Tenant, OwnerId = tenantId,
            StorageProviderId = providerId, ParentAllocationId = null, RootAllocationId = id,
            GrantedBytes = granted, UsedBytes = used, AllocatedToChildrenBytes = 0
        };
    }

    private static QuotaAllocation MakeChildAlloc(Guid tenantId, QuotaAllocation parent,
        QuotaOwnerKind kind, Guid ownerId, long granted, long used = 0)
    {
        return new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId, OwnerKind = kind, OwnerId = ownerId,
            StorageProviderId = parent.StorageProviderId,
            ParentAllocationId = parent.Id, RootAllocationId = parent.RootAllocationId,
            GrantedBytes = granted, UsedBytes = used, AllocatedToChildrenBytes = 0
        };
    }

    [Fact]
    public async Task Pick_ReturnsLeafWithSufficientChainFreeBytes()
    {
        using var context = TestDbContextFactory.Create();
        var provider = MakeProvider();
        var tenant = MakeTenant(provider);
        var dept = MakeDepartment(tenant.Id);
        var user = MakeUser(tenant.Id, dept.Id);
        var userQuota = MakeUserQuota(user.Id, 5L * 1024 * 1024 * 1024);

        // Tenant alloc: 10GB granted, 0 used
        var tenantAlloc = MakeTenantAlloc(tenant.Id, provider.Id, 10L * 1024 * 1024 * 1024);
        // Dept alloc under tenant
        var deptAlloc = MakeChildAlloc(tenant.Id, tenantAlloc, QuotaOwnerKind.Department, dept.Id, 5L * 1024 * 1024 * 1024);
        tenantAlloc.AllocatedToChildrenBytes = deptAlloc.GrantedBytes;
        // User alloc under dept
        var userAlloc = MakeChildAlloc(tenant.Id, deptAlloc, QuotaOwnerKind.User, user.Id, 2L * 1024 * 1024 * 1024);
        deptAlloc.AllocatedToChildrenBytes = userAlloc.GrantedBytes;
        userAlloc.StorageProvider = provider;

        context.StorageProviders.Add(provider);
        context.Tenants.Add(tenant);
        context.Departments.Add(dept);
        context.Users.Add(user);
        context.UserStorageQuotas.Add(userQuota);
        context.QuotaAllocations.AddRange(tenantAlloc, deptAlloc, userAlloc);
        await context.SaveChangesAsync();

        var svc = new QuotaPlacementService(context, Mock.Of<IStorageProviderAlertMonitor>(), Mock.Of<IQuotaRehomeService>());
        var driveRef = new DriveRef(DriveKind.Personal, user.Id, tenant.Id, dept.Id);

        var picked = await svc.PickAsync(driveRef, 500L * 1024 * 1024, CancellationToken.None);

        picked.Id.Should().Be(userAlloc.Id);
    }

    [Fact]
    public async Task Pick_LockedWhenUserTotalUsedExceedsQuota_EvenIfAPartHasRoom()
    {
        // spec 6.3: G free 4GB nhưng tổng used 16 > quota 14 → lỗi
        using var context = TestDbContextFactory.Create();
        var provider = MakeProvider();
        var tenant = MakeTenant(provider, 100L * 1024 * 1024 * 1024);
        var dept = MakeDepartment(tenant.Id, 50L * 1024 * 1024 * 1024);
        var user = MakeUser(tenant.Id, dept.Id);
        // User quota: 14GB granted, but 16GB used (over quota)
        var userQuota = MakeUserQuota(user.Id, 14L * 1024 * 1024 * 1024, 16L * 1024 * 1024 * 1024);

        var tenantAlloc = MakeTenantAlloc(tenant.Id, provider.Id, 100L * 1024 * 1024 * 1024);
        var deptAlloc = MakeChildAlloc(tenant.Id, tenantAlloc, QuotaOwnerKind.Department, dept.Id, 50L * 1024 * 1024 * 1024);
        // User alloc has room: 4GB free
        var userAlloc = MakeChildAlloc(tenant.Id, deptAlloc, QuotaOwnerKind.User, user.Id, 20L * 1024 * 1024 * 1024, 16L * 1024 * 1024 * 1024);
        userAlloc.StorageProvider = provider;

        context.StorageProviders.Add(provider);
        context.Tenants.Add(tenant);
        context.Departments.Add(dept);
        context.Users.Add(user);
        context.UserStorageQuotas.Add(userQuota);
        context.QuotaAllocations.AddRange(tenantAlloc, deptAlloc, userAlloc);
        await context.SaveChangesAsync();

        var svc = new QuotaPlacementService(context, Mock.Of<IStorageProviderAlertMonitor>(), Mock.Of<IQuotaRehomeService>());
        var driveRef = new DriveRef(DriveKind.Personal, user.Id, tenant.Id, dept.Id);

        var act = () => svc.PickAsync(driveRef, 1024, CancellationToken.None);

        await act.Should().ThrowAsync<UploadQuotaExceededException>()
            .WithMessage("*vượt hạn mức*");
    }

    [Fact]
    public async Task Pick_UserWithZeroQuota_Rejected()
    {
        using var context = TestDbContextFactory.Create();
        var provider = MakeProvider();
        var tenant = MakeTenant(provider);
        var dept = MakeDepartment(tenant.Id);
        var user = MakeUser(tenant.Id, dept.Id);
        // Zero quota = still locked (UsedBytes 0 >= QuotaBytes 0)
        var userQuota = MakeUserQuota(user.Id, 0L);

        context.StorageProviders.Add(provider);
        context.Tenants.Add(tenant);
        context.Departments.Add(dept);
        context.Users.Add(user);
        context.UserStorageQuotas.Add(userQuota);
        await context.SaveChangesAsync();

        var svc = new QuotaPlacementService(context, Mock.Of<IStorageProviderAlertMonitor>(), Mock.Of<IQuotaRehomeService>());
        var driveRef = new DriveRef(DriveKind.Personal, user.Id, tenant.Id, dept.Id);

        var act = () => svc.PickAsync(driveRef, 1024, CancellationToken.None);

        await act.Should().ThrowAsync<UploadQuotaExceededException>();
    }

    [Fact]
    public async Task Pick_LockedWhenDepartmentAggregateOver()
    {
        using var context = TestDbContextFactory.Create();
        var provider = MakeProvider();
        var tenant = MakeTenant(provider, 100L * 1024 * 1024 * 1024);
        // Department over quota: quotaBytes < usedBytes
        var dept = new Department
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "Dept", Code = "D1",
            QuotaBytes = 5L * 1024 * 1024 * 1024,
            UsedBytes = 6L * 1024 * 1024 * 1024,
            IsActive = true
        };
        var user = MakeUser(tenant.Id, dept.Id);
        var userQuota = MakeUserQuota(user.Id, 10L * 1024 * 1024 * 1024);

        context.StorageProviders.Add(provider);
        context.Tenants.Add(tenant);
        context.Departments.Add(dept);
        context.Users.Add(user);
        context.UserStorageQuotas.Add(userQuota);
        await context.SaveChangesAsync();

        var svc = new QuotaPlacementService(context, Mock.Of<IStorageProviderAlertMonitor>(), Mock.Of<IQuotaRehomeService>());
        var driveRef = new DriveRef(DriveKind.Personal, user.Id, tenant.Id, dept.Id);

        var act = () => svc.PickAsync(driveRef, 1024, CancellationToken.None);

        await act.Should().ThrowAsync<UploadQuotaExceededException>()
            .WithMessage("*vượt hạn mức*");
    }

    [Fact]
    public async Task Pick_ThrowsNotEnoughParts_WhenNoLeafAllocations()
    {
        using var context = TestDbContextFactory.Create();
        var provider = MakeProvider();
        var tenant = MakeTenant(provider);
        var dept = MakeDepartment(tenant.Id);
        var user = MakeUser(tenant.Id, dept.Id);
        var userQuota = MakeUserQuota(user.Id, 5L * 1024 * 1024 * 1024);

        context.StorageProviders.Add(provider);
        context.Tenants.Add(tenant);
        context.Departments.Add(dept);
        context.Users.Add(user);
        context.UserStorageQuotas.Add(userQuota);
        // No QuotaAllocations for the user
        await context.SaveChangesAsync();

        var svc = new QuotaPlacementService(context, Mock.Of<IStorageProviderAlertMonitor>(), Mock.Of<IQuotaRehomeService>());
        var driveRef = new DriveRef(DriveKind.Personal, user.Id, tenant.Id, dept.Id);

        var act = () => svc.PickAsync(driveRef, 1024, CancellationToken.None);

        await act.Should().ThrowAsync<UploadQuotaExceededException>()
            .WithMessage("*không còn phần dung lượng*");
    }

    [Fact]
    public async Task IsUploadLockedAsync_FalseWhenAllLevelsHaveRoom()
    {
        using var context = TestDbContextFactory.Create();
        var provider = MakeProvider();
        var tenant = MakeTenant(provider, 20L * 1024 * 1024 * 1024);
        tenant.StorageUsedBytes = 1L * 1024 * 1024 * 1024;
        var dept = MakeDepartment(tenant.Id, 10L * 1024 * 1024 * 1024);
        dept.UsedBytes = 0;
        var user = MakeUser(tenant.Id, dept.Id);
        var userQuota = MakeUserQuota(user.Id, 5L * 1024 * 1024 * 1024, 0);

        context.StorageProviders.Add(provider);
        context.Tenants.Add(tenant);
        context.Departments.Add(dept);
        context.Users.Add(user);
        context.UserStorageQuotas.Add(userQuota);
        await context.SaveChangesAsync();

        var svc = new QuotaPlacementService(context, Mock.Of<IStorageProviderAlertMonitor>(), Mock.Of<IQuotaRehomeService>());
        var driveRef = new DriveRef(DriveKind.Personal, user.Id, tenant.Id, dept.Id);

        var locked = await svc.IsUploadLockedAsync(driveRef, CancellationToken.None);

        locked.Should().BeFalse();
    }

    [Fact]
    public async Task SharedQuotaDto_IsUploadLocked_WhenDepartmentAggregateOver()
    {
        using var context = TestDbContextFactory.Create();
        var provider = MakeProvider();
        var tenant = MakeTenant(provider, 100L * 1024 * 1024 * 1024);
        var dept = new Department
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "Dept", Code = "D1",
            SharedQuotaBytes = 5L * 1024 * 1024 * 1024,
            SharedUsedBytes = 5L * 1024 * 1024 * 1024,
            IsActive = true
        };

        context.StorageProviders.Add(provider);
        context.Tenants.Add(tenant);
        context.Departments.Add(dept);
        await context.SaveChangesAsync();

        var svc = new QuotaPlacementService(context, Mock.Of<IStorageProviderAlertMonitor>(), Mock.Of<IQuotaRehomeService>());
        var driveRef = new DriveRef(DriveKind.DepartmentShared, dept.Id, tenant.Id, dept.Id);

        var locked = await svc.IsUploadLockedAsync(driveRef, CancellationToken.None);

        locked.Should().BeTrue();
    }

    [Fact]
    public async Task Pick_FollowsSpecExample_2GBToOneDrive_Then500MBToGoogle()
    {
        // Spec example: FIFO pick across two allocations.
        // PickForUpload orders by (RootCreatedAt, CreatedAt, AllocationId).
        // When timestamps are equal (in-memory DB sets all to same UtcNow),
        // AllocationId tiebreaker ensures deterministic order: smaller GUID wins.
        // We assign allocAId < allocBId so OneDrive (A) is always picked first.
        using var context = TestDbContextFactory.Create();
        var providerA = new StorageProvider
        {
            Id = Guid.NewGuid(), Name = "OneDrive", Type = StorageProviderType.OneDrive, IsActive = true,
            TotalCapacityBytes = 100L * 1024 * 1024 * 1024
        };
        var providerB = new StorageProvider
        {
            Id = Guid.NewGuid(), Name = "Google", Type = StorageProviderType.GoogleDrive, IsActive = true,
            TotalCapacityBytes = 100L * 1024 * 1024 * 1024
        };
        var tenant = new Tenant { Id = Guid.NewGuid(), Name = "T", Code = "T1",
            StorageQuotaBytes = 100L * 1024 * 1024 * 1024 };
        var dept = MakeDepartment(tenant.Id, 50L * 1024 * 1024 * 1024);
        var user = MakeUser(tenant.Id, dept.Id);
        var userQuota = MakeUserQuota(user.Id, 30L * 1024 * 1024 * 1024);

        // Use deterministic GUIDs: allocAId < allocBId so FIFO tiebreaker always picks A first.
        var allocAId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var allocBId = Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff");

        var allocA = new QuotaAllocation
        {
            Id = allocAId, TenantId = tenant.Id, OwnerKind = QuotaOwnerKind.User, OwnerId = user.Id,
            StorageProviderId = providerA.Id, RootAllocationId = allocAId,
            GrantedBytes = 2L * 1024 * 1024 * 1024, UsedBytes = 0, StorageProvider = providerA
        };
        var allocB = new QuotaAllocation
        {
            Id = allocBId, TenantId = tenant.Id, OwnerKind = QuotaOwnerKind.User, OwnerId = user.Id,
            StorageProviderId = providerB.Id, RootAllocationId = allocBId,
            GrantedBytes = 10L * 1024 * 1024 * 1024, UsedBytes = 0, StorageProvider = providerB
        };

        context.StorageProviders.AddRange(providerA, providerB);
        context.Tenants.Add(tenant);
        context.Departments.Add(dept);
        context.Users.Add(user);
        context.UserStorageQuotas.Add(userQuota);
        context.QuotaAllocations.AddRange(allocA, allocB);
        await context.SaveChangesAsync();

        var svc = new QuotaPlacementService(context, Mock.Of<IStorageProviderAlertMonitor>(), Mock.Of<IQuotaRehomeService>());
        var driveRef = new DriveRef(DriveKind.Personal, user.Id, tenant.Id, dept.Id);

        // First pick: 2GB → must select OneDrive (allocation A, smaller GUID = FIFO winner)
        var firstAllocation = await svc.PickAsync(driveRef, 2L * 1024 * 1024 * 1024, CancellationToken.None);
        firstAllocation.StorageProviderId.Should().Be(providerA.Id,
            "OneDrive allocation has smaller GUID and FIFO selects it first");

        // Mark alloc A as fully used (simulate BeginAsync reserved 2GB)
        allocA.UsedBytes = 2L * 1024 * 1024 * 1024;
        await context.SaveChangesAsync();

        // Second pick: 500MB → must select Google (allocation A is now full)
        var secondAllocation = await svc.PickAsync(driveRef, 500L * 1024 * 1024, CancellationToken.None);
        secondAllocation.StorageProviderId.Should().Be(providerB.Id,
            "OneDrive allocation is now full; Google Drive allocation is selected for the second pick");
    }

    [Fact]
    public async Task Pick_NotLocked_WhenOnlyOnePartOverused_ButAggregateNotExceeded()
    {
        // Spec: locked only when aggregate UsedBytes >= QuotaBytes. One alloc part over, but user total ok → not locked.
        using var context = TestDbContextFactory.Create();
        var provider = MakeProvider();
        var tenant = MakeTenant(provider, 100L * 1024 * 1024 * 1024);
        var dept = MakeDepartment(tenant.Id, 50L * 1024 * 1024 * 1024);
        var user = MakeUser(tenant.Id, dept.Id);
        // User aggregate quota: 14GB granted, 10GB used → NOT locked at aggregate level
        var userQuota = MakeUserQuota(user.Id, 14L * 1024 * 1024 * 1024, 10L * 1024 * 1024 * 1024);

        var tenantAlloc = MakeTenantAlloc(tenant.Id, provider.Id, 100L * 1024 * 1024 * 1024);
        var deptAlloc = MakeChildAlloc(tenant.Id, tenantAlloc, QuotaOwnerKind.Department, dept.Id, 50L * 1024 * 1024 * 1024);
        // One allocation part: over its own GrantedBytes (8GB used of 8GB granted = exactly full → but aggregate still ok)
        var userAllocFull = MakeChildAlloc(tenant.Id, deptAlloc, QuotaOwnerKind.User, user.Id, 8L * 1024 * 1024 * 1024, 8L * 1024 * 1024 * 1024);
        // Another allocation part: 6GB free
        var userAllocFree = MakeChildAlloc(tenant.Id, deptAlloc, QuotaOwnerKind.User, user.Id, 6L * 1024 * 1024 * 1024, 2L * 1024 * 1024 * 1024);
        userAllocFull.StorageProvider = provider;
        userAllocFree.StorageProvider = provider;

        context.StorageProviders.Add(provider);
        context.Tenants.Add(tenant);
        context.Departments.Add(dept);
        context.Users.Add(user);
        context.UserStorageQuotas.Add(userQuota);
        context.QuotaAllocations.AddRange(tenantAlloc, deptAlloc, userAllocFull, userAllocFree);
        await context.SaveChangesAsync();

        var svc = new QuotaPlacementService(context, Mock.Of<IStorageProviderAlertMonitor>(), Mock.Of<IQuotaRehomeService>());
        var driveRef = new DriveRef(DriveKind.Personal, user.Id, tenant.Id, dept.Id);

        // Should not be locked (aggregate not exceeded), and should pick the free allocation
        var locked = await svc.IsUploadLockedAsync(driveRef, CancellationToken.None);
        locked.Should().BeFalse();

        var picked = await svc.PickAsync(driveRef, 1L * 1024 * 1024 * 1024, CancellationToken.None);
        picked.Id.Should().Be(userAllocFree.Id);
    }

    [Fact]
    public async Task Pick_WhenAncestorGrantedBelowUsed_RejectsWithNoPart()
    {
        // Dept part Granted 4GB Used 5GB (ancestor over-used), user part còn chỗ → PickAsync ném UploadQuotaExceededException.
        // IsUploadLockedAsync kiểm tra aggregate: Department.UsedBytes >= Department.QuotaBytes → ném Locked.
        // Nếu aggregate không khoá nhưng chain free < 0 → ném NoPart.
        using var context = TestDbContextFactory.Create();
        var provider = MakeProvider();
        var tenant = MakeTenant(provider, 100L * 1024 * 1024 * 1024);
        // Department aggregate không khoá (QuotaBytes > UsedBytes), nhưng phần alloc over-used
        var dept = new Department
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "Dept", Code = "D1",
            QuotaBytes = 10L * 1024 * 1024 * 1024,
            UsedBytes = 3L * 1024 * 1024 * 1024, // aggregate chưa khoá
            IsActive = true
        };
        var user = MakeUser(tenant.Id, dept.Id);
        var userQuota = MakeUserQuota(user.Id, 10L * 1024 * 1024 * 1024);

        var tenantAlloc = MakeTenantAlloc(tenant.Id, provider.Id, 100L * 1024 * 1024 * 1024);
        // Dept alloc: Granted 4GB, Used 5GB → ChainFreeBytes ở ancestor = 4 - 5 = -1 (âm)
        var deptAlloc = MakeChildAlloc(tenant.Id, tenantAlloc, QuotaOwnerKind.Department, dept.Id,
            4L * 1024 * 1024 * 1024, 5L * 1024 * 1024 * 1024);
        // User alloc under dept: Granted 3GB, Used 0 → leaf free = 3GB, nhưng chain min = min(3, -1) = -1
        var userAlloc = MakeChildAlloc(tenant.Id, deptAlloc, QuotaOwnerKind.User, user.Id,
            3L * 1024 * 1024 * 1024, 0);
        userAlloc.StorageProvider = provider;

        context.StorageProviders.Add(provider);
        context.Tenants.Add(tenant);
        context.Departments.Add(dept);
        context.Users.Add(user);
        context.UserStorageQuotas.Add(userQuota);
        context.QuotaAllocations.AddRange(tenantAlloc, deptAlloc, userAlloc);
        await context.SaveChangesAsync();

        var svc = new QuotaPlacementService(context, Mock.Of<IStorageProviderAlertMonitor>(), Mock.Of<IQuotaRehomeService>());
        var driveRef = new DriveRef(DriveKind.Personal, user.Id, tenant.Id, dept.Id);

        var act = () => svc.PickAsync(driveRef, 1024, CancellationToken.None);
        var ex = await act.Should().ThrowAsync<UploadQuotaExceededException>();

        // Thông báo phải là Locked (aggregate dept khoá) hoặc NoPart (chain free < size)
        var msg = ex.Which.Message;
        (msg == QuotaMessages.Locked || msg == QuotaMessages.NoPart).Should().BeTrue(
            $"Expected '{QuotaMessages.Locked}' or '{QuotaMessages.NoPart}' but got '{msg}'");
    }

    // ── Task 9 tests ─────────────────────────────────────────────────────────

    [Fact]
    public async Task Pick_TenantNearlyFull_FileDoesNotFit_RejectedLocked()
    {
        // Tenant quota 100GB used 99GB, OneDrive chain 10GB, file 10GB → 99+10=109 > 100 → Locked.
        using var context = TestDbContextFactory.Create();
        var provider = MakeProvider();
        var tenant = MakeTenant(provider, 100L * 1024 * 1024 * 1024);
        tenant.StorageUsedBytes = 99L * 1024 * 1024 * 1024;
        var dept = MakeDepartment(tenant.Id, 50L * 1024 * 1024 * 1024);
        var user = MakeUser(tenant.Id, dept.Id);
        var userQuota = MakeUserQuota(user.Id, 20L * 1024 * 1024 * 1024);

        var tenantAlloc = MakeTenantAlloc(tenant.Id, provider.Id, 100L * 1024 * 1024 * 1024);
        var deptAlloc = MakeChildAlloc(tenant.Id, tenantAlloc, QuotaOwnerKind.Department, dept.Id, 50L * 1024 * 1024 * 1024);
        var userAlloc = MakeChildAlloc(tenant.Id, deptAlloc, QuotaOwnerKind.User, user.Id, 10L * 1024 * 1024 * 1024);
        userAlloc.StorageProvider = provider;

        context.StorageProviders.Add(provider);
        context.Tenants.Add(tenant);
        context.Departments.Add(dept);
        context.Users.Add(user);
        context.UserStorageQuotas.Add(userQuota);
        context.QuotaAllocations.AddRange(tenantAlloc, deptAlloc, userAlloc);
        await context.SaveChangesAsync();

        var svc = new QuotaPlacementService(context, Mock.Of<IStorageProviderAlertMonitor>(), Mock.Of<IQuotaRehomeService>());
        var driveRef = new DriveRef(DriveKind.Personal, user.Id, tenant.Id, dept.Id);

        var act = () => svc.PickAsync(driveRef, 10L * 1024 * 1024 * 1024, CancellationToken.None);

        await act.Should().ThrowAsync<UploadQuotaExceededException>()
            .WithMessage(QuotaMessages.Locked);
    }

    [Fact]
    public async Task Uploadable_TenantNearlyFull_IsOneGiB()
    {
        // Tenant quota 100GB, used 99GB → levelRoom = 1GB; bestExisting from chain.
        using var context = TestDbContextFactory.Create();
        var provider = new StorageProvider
        {
            Id = Guid.NewGuid(), Name = "P", Type = StorageProviderType.Local, IsActive = true,
            TotalCapacityBytes = 200L * 1024 * 1024 * 1024
        };
        var tenant = MakeTenant(provider, 100L * 1024 * 1024 * 1024);
        tenant.StorageUsedBytes = 99L * 1024 * 1024 * 1024;
        var dept = MakeDepartment(tenant.Id, 50L * 1024 * 1024 * 1024);
        var user = MakeUser(tenant.Id, dept.Id);
        var userQuota = MakeUserQuota(user.Id, 20L * 1024 * 1024 * 1024);

        var tenantAlloc = MakeTenantAlloc(tenant.Id, provider.Id, 20L * 1024 * 1024 * 1024);
        var deptAlloc = MakeChildAlloc(tenant.Id, tenantAlloc, QuotaOwnerKind.Department, dept.Id, 10L * 1024 * 1024 * 1024);
        var userAlloc = MakeChildAlloc(tenant.Id, deptAlloc, QuotaOwnerKind.User, user.Id, 5L * 1024 * 1024 * 1024);
        userAlloc.StorageProvider = provider;

        context.StorageProviders.Add(provider);
        context.Tenants.Add(tenant);
        context.Departments.Add(dept);
        context.Users.Add(user);
        context.UserStorageQuotas.Add(userQuota);
        context.QuotaAllocations.AddRange(tenantAlloc, deptAlloc, userAlloc);
        await context.SaveChangesAsync();

        var svc = new QuotaPlacementService(context, Mock.Of<IStorageProviderAlertMonitor>(), Mock.Of<IQuotaRehomeService>());
        var driveRef = new DriveRef(DriveKind.Personal, user.Id, tenant.Id, dept.Id);

        var uploadable = await svc.GetUploadableBytesAsync(driveRef, CancellationToken.None);

        // levelRoom = min(user:20GB, dept:50GB, tenant:1GB) = 1GB; bestExisting = 5GB chain free.
        uploadable.Should().Be(1L * 1024 * 1024 * 1024);
    }

    [Fact]
    public async Task Uploadable_AnyLevelLocked_IsZero()
    {
        using var context = TestDbContextFactory.Create();
        var provider = MakeProvider();
        var tenant = MakeTenant(provider, 100L * 1024 * 1024 * 1024);
        var dept = MakeDepartment(tenant.Id, 10L * 1024 * 1024 * 1024);
        dept.UsedBytes = 10L * 1024 * 1024 * 1024; // locked at dept level
        var user = MakeUser(tenant.Id, dept.Id);
        var userQuota = MakeUserQuota(user.Id, 5L * 1024 * 1024 * 1024);

        context.StorageProviders.Add(provider);
        context.Tenants.Add(tenant);
        context.Departments.Add(dept);
        context.Users.Add(user);
        context.UserStorageQuotas.Add(userQuota);
        await context.SaveChangesAsync();

        var svc = new QuotaPlacementService(context, Mock.Of<IStorageProviderAlertMonitor>(), Mock.Of<IQuotaRehomeService>());
        var driveRef = new DriveRef(DriveKind.Personal, user.Id, tenant.Id, dept.Id);

        var uploadable = await svc.GetUploadableBytesAsync(driveRef, CancellationToken.None);

        uploadable.Should().Be(0L);
    }

    [Fact]
    public async Task Pick_CurrentProviderFull_OtherExistingPartFits_PicksOther_AndReportsFull()
    {
        // ProviderA: chain free 5GB, real free 0 → skip; ProviderB: chain free 5GB, real free 10GB → pick.
        using var context = TestDbContextFactory.Create();
        var providerA = new StorageProvider
        {
            Id = Guid.NewGuid(), Name = "FullProvider", Type = StorageProviderType.Local, IsActive = true,
            TotalCapacityBytes = 10L * 1024 * 1024 * 1024,
            UsedCapacityBytes = 10L * 1024 * 1024 * 1024 // full
        };
        var providerB = new StorageProvider
        {
            Id = Guid.NewGuid(), Name = "FreeProvider", Type = StorageProviderType.OneDrive, IsActive = true,
            TotalCapacityBytes = 20L * 1024 * 1024 * 1024,
            UsedCapacityBytes = 0
        };
        var tenant = new Tenant { Id = Guid.NewGuid(), Name = "T", Code = "T1",
            StorageQuotaBytes = 100L * 1024 * 1024 * 1024 };
        var dept = MakeDepartment(tenant.Id, 50L * 1024 * 1024 * 1024);
        var user = MakeUser(tenant.Id, dept.Id);
        var userQuota = MakeUserQuota(user.Id, 20L * 1024 * 1024 * 1024);

        var allocAId = Guid.Parse("11111111-0000-0000-0000-000000000001");
        var allocBId = Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff");

        var allocA = new QuotaAllocation
        {
            Id = allocAId, TenantId = tenant.Id, OwnerKind = QuotaOwnerKind.User, OwnerId = user.Id,
            StorageProviderId = providerA.Id, RootAllocationId = allocAId,
            GrantedBytes = 5L * 1024 * 1024 * 1024, UsedBytes = 0, StorageProvider = providerA
        };
        var allocB = new QuotaAllocation
        {
            Id = allocBId, TenantId = tenant.Id, OwnerKind = QuotaOwnerKind.User, OwnerId = user.Id,
            StorageProviderId = providerB.Id, RootAllocationId = allocBId,
            GrantedBytes = 5L * 1024 * 1024 * 1024, UsedBytes = 0, StorageProvider = providerB
        };

        context.StorageProviders.AddRange(providerA, providerB);
        context.Tenants.Add(tenant);
        context.Departments.Add(dept);
        context.Users.Add(user);
        context.UserStorageQuotas.Add(userQuota);
        context.QuotaAllocations.AddRange(allocA, allocB);
        await context.SaveChangesAsync();

        var alertMonitor = new Mock<IStorageProviderAlertMonitor>();
        var svc = new QuotaPlacementService(context, alertMonitor.Object, Mock.Of<IQuotaRehomeService>());
        var driveRef = new DriveRef(DriveKind.Personal, user.Id, tenant.Id, dept.Id);

        var picked = await svc.PickAsync(driveRef, 1L * 1024 * 1024 * 1024, CancellationToken.None);

        picked.StorageProviderId.Should().Be(providerB.Id, "providerA real space is 0");
        // ProviderA was full and caused rejection → ReportFullAsync must be called.
        alertMonitor.Verify(m => m.ReportFullAsync(providerA.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Pick_OnlyProviderFull_ThrowsProviderFull_AndReportsFull()
    {
        // Only one provider, real space 0 → throw ProviderFull and report.
        using var context = TestDbContextFactory.Create();
        var provider = new StorageProvider
        {
            Id = Guid.NewGuid(), Name = "FullProvider", Type = StorageProviderType.Local, IsActive = true,
            TotalCapacityBytes = 5L * 1024 * 1024 * 1024,
            UsedCapacityBytes = 5L * 1024 * 1024 * 1024 // full
        };
        var tenant = new Tenant { Id = Guid.NewGuid(), Name = "T", Code = "T1",
            StorageQuotaBytes = 100L * 1024 * 1024 * 1024 };
        var dept = MakeDepartment(tenant.Id, 50L * 1024 * 1024 * 1024);
        var user = MakeUser(tenant.Id, dept.Id);
        var userQuota = MakeUserQuota(user.Id, 20L * 1024 * 1024 * 1024);

        var tenantAlloc = MakeTenantAlloc(tenant.Id, provider.Id, 20L * 1024 * 1024 * 1024);
        var deptAlloc = MakeChildAlloc(tenant.Id, tenantAlloc, QuotaOwnerKind.Department, dept.Id, 10L * 1024 * 1024 * 1024);
        var userAlloc = MakeChildAlloc(tenant.Id, deptAlloc, QuotaOwnerKind.User, user.Id, 5L * 1024 * 1024 * 1024);
        userAlloc.StorageProvider = provider;

        context.StorageProviders.Add(provider);
        context.Tenants.Add(tenant);
        context.Departments.Add(dept);
        context.Users.Add(user);
        context.UserStorageQuotas.Add(userQuota);
        context.QuotaAllocations.AddRange(tenantAlloc, deptAlloc, userAlloc);
        await context.SaveChangesAsync();

        var alertMonitor = new Mock<IStorageProviderAlertMonitor>();
        var svc = new QuotaPlacementService(context, alertMonitor.Object, Mock.Of<IQuotaRehomeService>());
        var driveRef = new DriveRef(DriveKind.Personal, user.Id, tenant.Id, dept.Id);

        var act = () => svc.PickAsync(driveRef, 1L * 1024 * 1024 * 1024, CancellationToken.None);

        await act.Should().ThrowAsync<UploadQuotaExceededException>()
            .WithMessage(QuotaMessages.ProviderFull);
        alertMonitor.Verify(m => m.ReportFullAsync(provider.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetMyQuota_ReturnsUploadableBytes()
    {
        // Test GetUploadableBytesAsync directly: unlocked drive with active part → non-zero.
        using var context = TestDbContextFactory.Create();
        var provider = new StorageProvider
        {
            Id = Guid.NewGuid(), Name = "P", Type = StorageProviderType.Local, IsActive = true,
            TotalCapacityBytes = 100L * 1024 * 1024 * 1024
        };
        var tenant = MakeTenant(provider, 100L * 1024 * 1024 * 1024);
        var dept = MakeDepartment(tenant.Id, 50L * 1024 * 1024 * 1024);
        var user = MakeUser(tenant.Id, dept.Id);
        var userQuota = MakeUserQuota(user.Id, 10L * 1024 * 1024 * 1024);

        var tenantAlloc = MakeTenantAlloc(tenant.Id, provider.Id, 20L * 1024 * 1024 * 1024);
        var deptAlloc = MakeChildAlloc(tenant.Id, tenantAlloc, QuotaOwnerKind.Department, dept.Id, 10L * 1024 * 1024 * 1024);
        var userAlloc = MakeChildAlloc(tenant.Id, deptAlloc, QuotaOwnerKind.User, user.Id, 4L * 1024 * 1024 * 1024);
        userAlloc.StorageProvider = provider;

        context.StorageProviders.Add(provider);
        context.Tenants.Add(tenant);
        context.Departments.Add(dept);
        context.Users.Add(user);
        context.UserStorageQuotas.Add(userQuota);
        context.QuotaAllocations.AddRange(tenantAlloc, deptAlloc, userAlloc);
        await context.SaveChangesAsync();

        var svc = new QuotaPlacementService(context, Mock.Of<IStorageProviderAlertMonitor>(), Mock.Of<IQuotaRehomeService>());
        var driveRef = new DriveRef(DriveKind.Personal, user.Id, tenant.Id, dept.Id);

        var uploadable = await svc.GetUploadableBytesAsync(driveRef, CancellationToken.None);

        // levelRoom = min(user:10GB, dept:50GB, tenant:100GB) = 10GB;
        // bestExisting = chainFree(userAlloc) = min(4GB, 10GB, 20GB) = 4GB;
        // rehomePotential = 0 (mock, no other provider available);
        // result = min(levelRoom=10GB, max(bestExisting=4GB, 0)) = 4GB.
        uploadable.Should().Be(4L * 1024 * 1024 * 1024);
    }

    [Theory]
    [InlineData(null, true, DriveKind.Personal)]
    [InlineData("", true, DriveKind.Personal)]
    [InlineData("personal", true, DriveKind.Personal)]
    [InlineData("PERSONAL", true, DriveKind.Personal)]
    [InlineData("Personal", true, DriveKind.Personal)]
    [InlineData("shared", true, DriveKind.DepartmentShared)]
    [InlineData("SHARED", true, DriveKind.DepartmentShared)]
    [InlineData("Shared", true, DriveKind.DepartmentShared)]
    [InlineData("team", false, default(DriveKind))]
    [InlineData("public", false, default(DriveKind))]
    public void DriveScopeParser_ParsesScopes(string? value, bool expectedOk, DriveKind expectedKind)
    {
        var ok = CleanArchCqrs.API.Controllers.DriveScopeParser.TryParse(value, out var kind);

        ok.Should().Be(expectedOk);
        if (expectedOk) kind.Should().Be(expectedKind);
    }
}
