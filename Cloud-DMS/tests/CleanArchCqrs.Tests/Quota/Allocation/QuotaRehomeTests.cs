using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.SystemAdmin.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Quota.Allocation;

/// <summary>
/// Unit test cho QuotaRehomeService â€” sá»­ dá»¥ng InMemory database.
/// </summary>
public class QuotaRehomeTests
{
    private const long GB = 1024L * 1024 * 1024;

    // â”€â”€ Helpers â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

    private static StorageProvider MakeProvider(bool isActive = true, long cap = 100 * 1024L * 1024 * 1024, long used = 0) =>
        new StorageProvider
        {
            Id = Guid.NewGuid(),
            Name = "P-" + Guid.NewGuid().ToString("N")[..4],
            Type = StorageProviderType.Local,
            IsActive = isActive,
            TotalCapacityBytes = cap,
            UsedCapacityBytes = used,
            ConfigEncrypted = string.Empty
        };

    private static Tenant MakeTenant(long quotaBytes = 100 * GB) =>
        new Tenant { Id = Guid.NewGuid(), Name = "T", Code = "T1", StorageQuotaBytes = quotaBytes };

    private static Department MakeDept(Guid tenantId, long quotaBytes = 50 * GB) =>
        new Department { Id = Guid.NewGuid(), TenantId = tenantId, Name = "D", Code = "D1", QuotaBytes = quotaBytes, IsActive = true };

    private static User MakeUser(Guid tenantId, Guid deptId) =>
        new User(tenantId, deptId, $"{Guid.NewGuid():N}@test.com", "F", "L", null);

    private static QuotaAllocation MakeTenantAlloc(Guid tenantId, Guid providerId, long granted)
    {
        var id = Guid.NewGuid();
        return new QuotaAllocation
        {
            Id = id, TenantId = tenantId, OwnerKind = QuotaOwnerKind.Tenant, OwnerId = tenantId,
            StorageProviderId = providerId, RootAllocationId = id,
            GrantedBytes = granted, AllocatedToChildrenBytes = 0, UsedBytes = 0, Version = 0
        };
    }

    private static QuotaAllocation MakeChildAlloc(Guid tenantId, QuotaAllocation parent,
        QuotaOwnerKind kind, Guid ownerId, long granted, long used = 0, long allocatedToChildren = 0)
    {
        return new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId,
            OwnerKind = kind, OwnerId = ownerId,
            StorageProviderId = parent.StorageProviderId,
            ParentAllocationId = parent.Id,
            RootAllocationId = parent.RootAllocationId,
            GrantedBytes = granted, UsedBytes = used,
            AllocatedToChildrenBytes = allocatedToChildren, Version = 0
        };
    }

    private static QuotaPlacementService MakePlacement(CleanArchCqrs.Infrastructure.Persistence.AppDbContext db,
        IQuotaRehomeService rehome) =>
        new QuotaPlacementService(db, Mock.Of<IStorageProviderAlertMonitor>(), rehome);

    // â”€â”€ Tests â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

    /// <summary>
    /// Ká»‹ch báº£n chÃ­nh: Google chain Ä‘áº§y, OneDrive Dept cÃ²n chá»—.
    /// Pick thÃ nh cÃ´ng sau khi rehome; tá»•ng A khÃ´ng Ä‘á»•i; AllocatedToChildren Ä‘iá»u chá»‰nh Ä‘Ãºng.
    /// </summary>
    [Fact]
    public async Task Rehome_GoogleChainFull_OneDriveDeptHasUnallocated_UploadGoesToOneDrive_TotalUnchanged()
    {
        using var db = TestDbContextFactory.Create();
        var tenant = MakeTenant();

        var googleProvider = MakeProvider(cap: 50 * GB, used: 4 * GB);
        var oneDriveProvider = MakeProvider(cap: 50 * GB, used: 0);
        var dept = MakeDept(tenant.Id);
        var user = MakeUser(tenant.Id, dept.Id);
        var userQuota = new UserStorageQuota { Id = Guid.NewGuid(), UserId = user.Id, QuotaBytes = 10 * GB };

        // Tenant allocs
        var tGoogle = MakeTenantAlloc(tenant.Id, googleProvider.Id, 10 * GB);
        tGoogle.AllocatedToChildrenBytes = 10 * GB; // Ä‘Ã£ cáº¥p háº¿t cho Dept
        var tOneDrive = MakeTenantAlloc(tenant.Id, oneDriveProvider.Id, 10 * GB);
        tOneDrive.AllocatedToChildrenBytes = 4 * GB; // Dept cÃ³ 4GB

        // Dept allocs
        var dGoogle = MakeChildAlloc(tenant.Id, tGoogle, QuotaOwnerKind.Department, dept.Id, 10 * GB, used: 4 * GB, allocatedToChildren: 6 * GB);
        dGoogle.StorageProviderId = googleProvider.Id;
        // Dept OneDrive: Granted 4GB, AllocatedToChildren = 0 â†’ cÃ²n 4GB chÆ°a chia
        var dOneDrive = MakeChildAlloc(tenant.Id, tOneDrive, QuotaOwnerKind.Department, dept.Id, 4 * GB, used: 0, allocatedToChildren: 0);
        dOneDrive.StorageProviderId = oneDriveProvider.Id;

        // User (A) Google leaf: Granted 6GB, Used 4GB â†’ sourceFree = 2GB
        var uGoogle = MakeChildAlloc(tenant.Id, dGoogle, QuotaOwnerKind.User, user.Id, 6 * GB, used: 4 * GB);
        uGoogle.StorageProviderId = googleProvider.Id;
        uGoogle.StorageProvider = googleProvider;

        db.StorageProviders.AddRange(googleProvider, oneDriveProvider);
        db.Tenants.Add(tenant);
        db.Departments.Add(dept);
        db.Users.Add(user);
        db.UserStorageQuotas.Add(userQuota);
        db.QuotaAllocations.AddRange(tGoogle, tOneDrive, dGoogle, dOneDrive, uGoogle);
        await db.SaveChangesAsync();

        var svc = new QuotaRehomeService(db, Mock.Of<IServiceProvider>(), NullLogger<QuotaRehomeService>.Instance);
        var drive = new DriveRef(DriveKind.Personal, user.Id, tenant.Id, dept.Id);

        var result = await svc.TryRehomeAsync(drive, 1 * GB, CancellationToken.None);

        result.Should().NotBeNull();
        result!.StorageProviderId.Should().Be(oneDriveProvider.Id);
        result.GrantedBytes.Should().Be(1 * GB);
        result.ParentAllocationId.Should().Be(dOneDrive.Id);

        // uGoogle Granted giáº£m 1GB
        var uGoogleReload = await db.QuotaAllocations.FindAsync(uGoogle.Id);
        uGoogleReload!.GrantedBytes.Should().Be(5 * GB);

        // dGoogle AllocatedToChildren giáº£m 1GB
        var dGoogleReload = await db.QuotaAllocations.FindAsync(dGoogle.Id);
        dGoogleReload!.AllocatedToChildrenBytes.Should().Be(5 * GB);

        // dOneDrive AllocatedToChildren tÄƒng 1GB
        var dOneDriveReload = await db.QuotaAllocations.FindAsync(dOneDrive.Id);
        dOneDriveReload!.AllocatedToChildrenBytes.Should().Be(1 * GB);

        // Tá»•ng user A = uGoogle.Granted + uOneDrive.Granted = 5GB + 1GB = 6GB (khÃ´ng Ä‘á»•i)
        var allUserAllocs = db.QuotaAllocations.Where(a => a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == user.Id).ToList();
        allUserAllocs.Sum(a => a.GrantedBytes).Should().Be(6 * GB);
    }

    /// <summary>
    /// OneDrive Ä‘Ã£ Ä‘Æ°á»£c cáº¥p háº¿t cho B, khÃ´ng cÃ²n unallocated â†’ rehome tháº¥t báº¡i, B khÃ´ng thay Ä‘á»•i.
    /// </summary>
    [Fact]
    public async Task Rehome_OneDriveAllocatedToB_Rejected_BUnchanged()
    {
        using var db = TestDbContextFactory.Create();
        var tenant = MakeTenant();
        var googleProvider = MakeProvider();
        var oneDriveProvider = MakeProvider(cap: 50 * GB, used: 0);
        var dept = MakeDept(tenant.Id);
        var userA = MakeUser(tenant.Id, dept.Id);
        var userB = MakeUser(tenant.Id, dept.Id);
        var quotaA = new UserStorageQuota { Id = Guid.NewGuid(), UserId = userA.Id, QuotaBytes = 10 * GB };

        var tGoogle = MakeTenantAlloc(tenant.Id, googleProvider.Id, 10 * GB);
        tGoogle.AllocatedToChildrenBytes = 10 * GB;
        var tOneDrive = MakeTenantAlloc(tenant.Id, oneDriveProvider.Id, 4 * GB);
        tOneDrive.AllocatedToChildrenBytes = 4 * GB;

        // Dept Google: full
        var dGoogle = MakeChildAlloc(tenant.Id, tGoogle, QuotaOwnerKind.Department, dept.Id, 10 * GB, used: 8 * GB, allocatedToChildren: 6 * GB);
        // Dept OneDrive: Granted 4GB, AllocatedToChildren 4GB (háº¿t â€” Ä‘Ã£ cáº¥p cho B)
        var dOneDrive = MakeChildAlloc(tenant.Id, tOneDrive, QuotaOwnerKind.Department, dept.Id, 4 * GB, used: 0, allocatedToChildren: 4 * GB);
        dOneDrive.StorageProviderId = oneDriveProvider.Id;

        // User A: Google leaf, sourceFree 2GB
        var uAGoogle = MakeChildAlloc(tenant.Id, dGoogle, QuotaOwnerKind.User, userA.Id, 6 * GB, used: 4 * GB);
        uAGoogle.StorageProvider = googleProvider;

        // User B: OneDrive leaf (Ä‘Ã£ nháº­n háº¿t 4GB)
        var uBOneDrive = MakeChildAlloc(tenant.Id, dOneDrive, QuotaOwnerKind.User, userB.Id, 4 * GB, used: 1 * GB);
        uBOneDrive.StorageProvider = oneDriveProvider;

        db.StorageProviders.AddRange(googleProvider, oneDriveProvider);
        db.Tenants.Add(tenant);
        db.Departments.Add(dept);
        db.Users.AddRange(userA, userB);
        db.UserStorageQuotas.Add(quotaA);
        db.QuotaAllocations.AddRange(tGoogle, tOneDrive, dGoogle, dOneDrive, uAGoogle, uBOneDrive);
        await db.SaveChangesAsync();

        var svc = new QuotaRehomeService(db, Mock.Of<IServiceProvider>(), NullLogger<QuotaRehomeService>.Instance);
        var drive = new DriveRef(DriveKind.Personal, userA.Id, tenant.Id, dept.Id);

        var result = await svc.TryRehomeAsync(drive, 1 * GB, CancellationToken.None);

        result.Should().BeNull("dOneDrive khÃ´ng cÃ²n unallocated");

        // B khÃ´ng Ä‘á»•i
        var uBReload = await db.QuotaAllocations.FindAsync(uBOneDrive.Id);
        uBReload!.GrantedBytes.Should().Be(4 * GB);
    }

    /// <summary>
    /// Dept khÃ´ng cÃ³ pháº§n trÃªn provider nÃ o khÃ¡c â†’ khÃ´ng táº¡o pháº§n Department má»›i, tráº£ null.
    /// </summary>
    [Fact]
    public async Task Rehome_DeptHasNoPartOnOtherProvider_NoDeptPartCreated_Rejected()
    {
        using var db = TestDbContextFactory.Create();
        var tenant = MakeTenant();
        var googleProvider = MakeProvider(cap: 50 * GB, used: 4 * GB);
        var dept = MakeDept(tenant.Id);
        var user = MakeUser(tenant.Id, dept.Id);
        var quota = new UserStorageQuota { Id = Guid.NewGuid(), UserId = user.Id, QuotaBytes = 10 * GB };

        var tGoogle = MakeTenantAlloc(tenant.Id, googleProvider.Id, 10 * GB);
        tGoogle.AllocatedToChildrenBytes = 6 * GB;
        var dGoogle = MakeChildAlloc(tenant.Id, tGoogle, QuotaOwnerKind.Department, dept.Id, 6 * GB, used: 5 * GB, allocatedToChildren: 5 * GB);
        var uGoogle = MakeChildAlloc(tenant.Id, dGoogle, QuotaOwnerKind.User, user.Id, 5 * GB, used: 4 * GB);
        uGoogle.StorageProvider = googleProvider;

        db.StorageProviders.Add(googleProvider);
        db.Tenants.Add(tenant);
        db.Departments.Add(dept);
        db.Users.Add(user);
        db.UserStorageQuotas.Add(quota);
        db.QuotaAllocations.AddRange(tGoogle, dGoogle, uGoogle);
        await db.SaveChangesAsync();

        var countBefore = db.QuotaAllocations.Count();
        var svc = new QuotaRehomeService(db, Mock.Of<IServiceProvider>(), NullLogger<QuotaRehomeService>.Instance);
        var drive = new DriveRef(DriveKind.Personal, user.Id, tenant.Id, dept.Id);

        var result = await svc.TryRehomeAsync(drive, 1 * GB, CancellationToken.None);

        result.Should().BeNull();
        db.QuotaAllocations.Count().Should().Be(countBefore, "khÃ´ng táº¡o thÃªm pháº§n Department má»›i");
    }

    /// <summary>
    /// Chá»§ Drive Ä‘Ã£ cÃ³ leaf trÃªn provider Ä‘Ã­ch â†’ grow existing, khÃ´ng táº¡o dÃ²ng má»›i.
    /// </summary>
    [Fact]
    public async Task Rehome_OwnerAlreadyHasLeafOnTarget_GrowsExistingLeaf_NoNewRow()
    {
        using var db = TestDbContextFactory.Create();
        var tenant = MakeTenant();
        var googleProvider = MakeProvider(cap: 50 * GB, used: 4 * GB);
        var oneDriveProvider = MakeProvider(cap: 50 * GB, used: 0);
        var dept = MakeDept(tenant.Id);
        var user = MakeUser(tenant.Id, dept.Id);
        var quota = new UserStorageQuota { Id = Guid.NewGuid(), UserId = user.Id, QuotaBytes = 10 * GB };

        var tGoogle = MakeTenantAlloc(tenant.Id, googleProvider.Id, 10 * GB);
        tGoogle.AllocatedToChildrenBytes = 10 * GB;
        var tOneDrive = MakeTenantAlloc(tenant.Id, oneDriveProvider.Id, 10 * GB);
        tOneDrive.AllocatedToChildrenBytes = 6 * GB;

        // dGoogle fully allocated â†’ khÃ´ng thá»ƒ dÃ¹ng lÃ m target
        var dGoogle = MakeChildAlloc(tenant.Id, tGoogle, QuotaOwnerKind.Department, dept.Id, 10 * GB, used: 4 * GB, allocatedToChildren: 10 * GB);
        var dOneDrive = MakeChildAlloc(tenant.Id, tOneDrive, QuotaOwnerKind.Department, dept.Id, 6 * GB, used: 0, allocatedToChildren: 3 * GB);
        dOneDrive.StorageProviderId = oneDriveProvider.Id;

        // User Ä‘Ã£ cÃ³ leaf trÃªn Google (sourceFree = 2GB) vÃ  OneDrive (existing)
        var uGoogle = MakeChildAlloc(tenant.Id, dGoogle, QuotaOwnerKind.User, user.Id, 10 * GB, used: 8 * GB);
        uGoogle.StorageProvider = googleProvider;

        // existing OneDrive leaf cá»§a user
        var uOneDriveExisting = MakeChildAlloc(tenant.Id, dOneDrive, QuotaOwnerKind.User, user.Id, 3 * GB, used: 1 * GB);
        uOneDriveExisting.StorageProvider = oneDriveProvider;

        db.StorageProviders.AddRange(googleProvider, oneDriveProvider);
        db.Tenants.Add(tenant);
        db.Departments.Add(dept);
        db.Users.Add(user);
        db.UserStorageQuotas.Add(quota);
        db.QuotaAllocations.AddRange(tGoogle, tOneDrive, dGoogle, dOneDrive, uGoogle, uOneDriveExisting);
        await db.SaveChangesAsync();

        var countBefore = db.QuotaAllocations.Count();
        var svc = new QuotaRehomeService(db, Mock.Of<IServiceProvider>(), NullLogger<QuotaRehomeService>.Instance);
        var drive = new DriveRef(DriveKind.Personal, user.Id, tenant.Id, dept.Id);

        var result = await svc.TryRehomeAsync(drive, 1 * GB, CancellationToken.None);

        result.Should().NotBeNull();
        result!.Id.Should().Be(uOneDriveExisting.Id, "grow existing leaf, khÃ´ng táº¡o dÃ²ng má»›i");
        db.QuotaAllocations.Count().Should().Be(countBefore, "khÃ´ng táº¡o dÃ²ng má»›i");

        var existing = await db.QuotaAllocations.FindAsync(uOneDriveExisting.Id);
        existing!.GrantedBytes.Should().Be(4 * GB, "tÄƒng 1GB vÃ o existing leaf");
    }

    /// <summary>
    /// Provider Ä‘Ã­ch khÃ´ng Ä‘á»§ dung lÆ°á»£ng tháº­t (RealFreeBytes &lt; size) â†’ khÃ´ng Ä‘Æ°á»£c chá»n.
    /// </summary>
    [Fact]
    public async Task Rehome_TargetProviderRealSpaceInsufficient_NotChosen()
    {
        using var db = TestDbContextFactory.Create();
        var tenant = MakeTenant();
        var googleProvider = MakeProvider(cap: 50 * GB, used: 4 * GB);
        // OneDrive: cap 4GB, used 3.5GB â†’ RealFree = 0.5GB < 1GB
        var oneDriveProvider = MakeProvider(cap: 4 * GB, used: (long)(3.5 * GB));
        var dept = MakeDept(tenant.Id);
        var user = MakeUser(tenant.Id, dept.Id);
        var quota = new UserStorageQuota { Id = Guid.NewGuid(), UserId = user.Id, QuotaBytes = 10 * GB };

        var tGoogle = MakeTenantAlloc(tenant.Id, googleProvider.Id, 10 * GB);
        tGoogle.AllocatedToChildrenBytes = 10 * GB;
        var tOneDrive = MakeTenantAlloc(tenant.Id, oneDriveProvider.Id, 4 * GB);
        tOneDrive.AllocatedToChildrenBytes = 0;

        var dGoogle = MakeChildAlloc(tenant.Id, tGoogle, QuotaOwnerKind.Department, dept.Id, 10 * GB, used: 9 * GB, allocatedToChildren: 6 * GB);
        var dOneDrive = MakeChildAlloc(tenant.Id, tOneDrive, QuotaOwnerKind.Department, dept.Id, 4 * GB, used: 0, allocatedToChildren: 0);
        dOneDrive.StorageProviderId = oneDriveProvider.Id;

        var uGoogle = MakeChildAlloc(tenant.Id, dGoogle, QuotaOwnerKind.User, user.Id, 6 * GB, used: 5 * GB);
        uGoogle.StorageProvider = googleProvider;

        db.StorageProviders.AddRange(googleProvider, oneDriveProvider);
        db.Tenants.Add(tenant);
        db.Departments.Add(dept);
        db.Users.Add(user);
        db.UserStorageQuotas.Add(quota);
        db.QuotaAllocations.AddRange(tGoogle, tOneDrive, dGoogle, dOneDrive, uGoogle);
        await db.SaveChangesAsync();

        var svc = new QuotaRehomeService(db, Mock.Of<IServiceProvider>(), NullLogger<QuotaRehomeService>.Instance);
        var drive = new DriveRef(DriveKind.Personal, user.Id, tenant.Id, dept.Id);

        var result = await svc.TryRehomeAsync(drive, 1 * GB, CancellationToken.None);

        result.Should().BeNull("provider OneDrive khÃ´ng Ä‘á»§ dung lÆ°á»£ng tháº­t");
    }

    /// <summary>
    /// Tá»•ng sourceFree cá»§a chá»§ Drive &lt; sizeBytes â†’ tá»« chá»‘i, khÃ´ng thay Ä‘á»•i gÃ¬.
    /// </summary>
    [Fact]
    public async Task Rehome_OwnerTotalInsufficient_RejectedWithoutChanges()
    {
        using var db = TestDbContextFactory.Create();
        var tenant = MakeTenant();
        var googleProvider = MakeProvider(cap: 50 * GB, used: 4 * GB);
        var oneDriveProvider = MakeProvider(cap: 50 * GB, used: 0);
        var dept = MakeDept(tenant.Id);
        var user = MakeUser(tenant.Id, dept.Id);
        var quota = new UserStorageQuota { Id = Guid.NewGuid(), UserId = user.Id, QuotaBytes = 10 * GB };

        var tGoogle = MakeTenantAlloc(tenant.Id, googleProvider.Id, 10 * GB);
        tGoogle.AllocatedToChildrenBytes = 10 * GB;
        var tOneDrive = MakeTenantAlloc(tenant.Id, oneDriveProvider.Id, 10 * GB);

        var dGoogle = MakeChildAlloc(tenant.Id, tGoogle, QuotaOwnerKind.Department, dept.Id, 10 * GB, used: 9 * GB, allocatedToChildren: 5 * GB);
        var dOneDrive = MakeChildAlloc(tenant.Id, tOneDrive, QuotaOwnerKind.Department, dept.Id, 10 * GB, used: 0, allocatedToChildren: 0);
        dOneDrive.StorageProviderId = oneDriveProvider.Id;

        // User chá»‰ cÃ²n 200MB free (< 1GB yÃªu cáº§u)
        var uGoogle = MakeChildAlloc(tenant.Id, dGoogle, QuotaOwnerKind.User, user.Id, 5 * GB, used: (long)(4.8 * GB));
        uGoogle.StorageProvider = googleProvider;

        db.StorageProviders.AddRange(googleProvider, oneDriveProvider);
        db.Tenants.Add(tenant);
        db.Departments.Add(dept);
        db.Users.Add(user);
        db.UserStorageQuotas.Add(quota);
        db.QuotaAllocations.AddRange(tGoogle, tOneDrive, dGoogle, dOneDrive, uGoogle);
        await db.SaveChangesAsync();

        var svc = new QuotaRehomeService(db, Mock.Of<IServiceProvider>(), NullLogger<QuotaRehomeService>.Instance);
        var drive = new DriveRef(DriveKind.Personal, user.Id, tenant.Id, dept.Id);

        var result = await svc.TryRehomeAsync(drive, 1 * GB, CancellationToken.None);

        result.Should().BeNull("tá»•ng sourceFree < sizeBytes");
        // uGoogle khÃ´ng Ä‘á»•i
        var uReload = await db.QuotaAllocations.FindAsync(uGoogle.Id);
        uReload!.GrantedBytes.Should().Be(5 * GB);
    }

    /// <summary>
    /// GetUploadableBytesAsync bao gá»“m rehomePotential (cÃ¹ng seed vá»›i test Ä‘áº§u).
    /// </summary>
    [Fact]
    public async Task Uploadable_IncludesRehomePotential()
    {
        using var db = TestDbContextFactory.Create();
        var tenant = MakeTenant(100 * GB);
        var googleProvider = MakeProvider(cap: 50 * GB, used: 4 * GB);
        var oneDriveProvider = MakeProvider(cap: 50 * GB, used: 0);
        var dept = MakeDept(tenant.Id, 50 * GB);
        dept.UsedBytes = 4 * GB;
        var user = MakeUser(tenant.Id, dept.Id);
        var userQuota = new UserStorageQuota { Id = Guid.NewGuid(), UserId = user.Id, QuotaBytes = 10 * GB, UsedBytes = 4 * GB };

        var tGoogle = MakeTenantAlloc(tenant.Id, googleProvider.Id, 10 * GB);
        tGoogle.AllocatedToChildrenBytes = 10 * GB;
        var tOneDrive = MakeTenantAlloc(tenant.Id, oneDriveProvider.Id, 10 * GB);
        tOneDrive.AllocatedToChildrenBytes = 4 * GB;

        var dGoogle = MakeChildAlloc(tenant.Id, tGoogle, QuotaOwnerKind.Department, dept.Id, 10 * GB, used: 4 * GB, allocatedToChildren: 6 * GB);
        var dOneDrive = MakeChildAlloc(tenant.Id, tOneDrive, QuotaOwnerKind.Department, dept.Id, 4 * GB, used: 0, allocatedToChildren: 0);
        dOneDrive.StorageProviderId = oneDriveProvider.Id;

        // User A: Google leaf 6GB, Used 4GB â†’ sourceFree = 2GB; chainFree â‰¥ 2GB on Google
        var uGoogle = MakeChildAlloc(tenant.Id, dGoogle, QuotaOwnerKind.User, user.Id, 6 * GB, used: 4 * GB);
        uGoogle.StorageProvider = googleProvider;

        db.StorageProviders.AddRange(googleProvider, oneDriveProvider);
        db.Tenants.Add(tenant);
        db.Departments.Add(dept);
        db.Users.Add(user);
        db.UserStorageQuotas.Add(userQuota);
        db.QuotaAllocations.AddRange(tGoogle, tOneDrive, dGoogle, dOneDrive, uGoogle);
        await db.SaveChangesAsync();

        var rehomeSvc = new QuotaRehomeService(db, Mock.Of<IServiceProvider>(), NullLogger<QuotaRehomeService>.Instance);
        var placementSvc = new QuotaPlacementService(db, Mock.Of<IStorageProviderAlertMonitor>(), rehomeSvc);
        var drive = new DriveRef(DriveKind.Personal, user.Id, tenant.Id, dept.Id);

        var uploadable = await placementSvc.GetUploadableBytesAsync(drive, CancellationToken.None);

        // levelRoom = min(userQuota 6GB, dept 46GB, tenant 96GB) = 6GB
        // bestExisting = chainFree cá»§a uGoogle = min(6GB-4GB=2GB, dGoogle=6GB-4GB=2GB, ...) = 2GB
        // rehomePotential = min(sourceFree 2GB, targetCapacity dOneDrive = 4GB) = 2GB
        // result = min(6GB, max(2GB, 2GB)) = 2GB
        uploadable.Should().Be(2 * GB);
    }

    /// <summary>
    /// Drive dÃ¹ng chung (DepartmentShared) hoáº¡t Ä‘á»™ng giá»‘ng User.
    /// </summary>
    [Fact]
    public async Task SharedDrive_RehomesLikeUser()
    {
        using var db = TestDbContextFactory.Create();
        var tenant = MakeTenant(100 * GB);
        var googleProvider = MakeProvider(cap: 50 * GB, used: 3 * GB);
        var oneDriveProvider = MakeProvider(cap: 50 * GB, used: 0);
        var dept = MakeDept(tenant.Id, 50 * GB);

        var tGoogle = MakeTenantAlloc(tenant.Id, googleProvider.Id, 20 * GB);
        tGoogle.AllocatedToChildrenBytes = 20 * GB;
        var tOneDrive = MakeTenantAlloc(tenant.Id, oneDriveProvider.Id, 10 * GB);
        tOneDrive.AllocatedToChildrenBytes = 5 * GB;

        // Dept pháº§n Google: Granted 20GB, AllocatedToChildren 10GB (shared)
        var dGoogle = MakeChildAlloc(tenant.Id, tGoogle, QuotaOwnerKind.Department, dept.Id, 20 * GB, used: 3 * GB, allocatedToChildren: 10 * GB);
        // Dept pháº§n OneDrive: Granted 5GB, AllocatedToChildren 0 â†’ cÃ²n 5GB
        var dOneDrive = MakeChildAlloc(tenant.Id, tOneDrive, QuotaOwnerKind.Department, dept.Id, 5 * GB, used: 0, allocatedToChildren: 0);
        dOneDrive.StorageProviderId = oneDriveProvider.Id;

        // DepartmentShared leaf on Google: Granted 10GB, Used 9GB â†’ sourceFree = 1GB
        var dsGoogle = MakeChildAlloc(tenant.Id, dGoogle, QuotaOwnerKind.DepartmentShared, dept.Id, 10 * GB, used: 9 * GB);
        dsGoogle.StorageProvider = googleProvider;

        db.StorageProviders.AddRange(googleProvider, oneDriveProvider);
        db.Tenants.Add(tenant);
        db.Departments.Add(dept);
        db.QuotaAllocations.AddRange(tGoogle, tOneDrive, dGoogle, dOneDrive, dsGoogle);
        await db.SaveChangesAsync();

        var svc = new QuotaRehomeService(db, Mock.Of<IServiceProvider>(), NullLogger<QuotaRehomeService>.Instance);
        // DepartmentShared drive: OwnerId = dept.Id
        var drive = new DriveRef(DriveKind.DepartmentShared, dept.Id, tenant.Id, dept.Id);

        var result = await svc.TryRehomeAsync(drive, 1 * GB, CancellationToken.None);

        result.Should().NotBeNull("DepartmentShared hoáº¡t Ä‘á»™ng nhÆ° User");
        result!.StorageProviderId.Should().Be(oneDriveProvider.Id);
        result.OwnerKind.Should().Be(QuotaOwnerKind.DepartmentShared);
        result.OwnerId.Should().Be(dept.Id);
    }
}


