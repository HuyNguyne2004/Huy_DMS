using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Features.Drive;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Tests.Quota.Allocation;

/// <summary>
/// Unit test cho <see cref="QuotaAllocationService"/> sử dụng EF InMemory.
/// Seed StorageProvider Google (CreatedAt sớm hơn) và OneDrive.
///
/// Lưu ý: EF InMemory không hiển thị entity Added trong query cho đến khi SaveChangesAsync.
/// Mỗi bước gọi service xong phải <c>await db.SaveChangesAsync()</c> (dùng đồng bộ SaveChanges
/// để tránh UpdateAuditableEntities ghi đè CreatedAt của seed).
/// Trong thực tế, caller mở transaction và gọi SaveChanges một lần.
/// </summary>
public sealed class QuotaAllocationServiceTests
{
    private const long GB = 1024L * 1024 * 1024;

    // Các mốc thời gian cố định — gán trực tiếp, tránh bị UpdateAuditableEntities ghi đè
    private static readonly DateTime GoogleCreatedAt   = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime OneDriveCreatedAt = new(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc);

    // ── Seed helpers ─────────────────────────────────────────────────────────

    private sealed class TestState
    {
        public AppDbContext Db          { get; init; } = null!;
        public Guid TenantId            { get; init; }
        public Guid DepartmentId        { get; init; }
        public Guid UserId              { get; init; }
        public Guid GoogleProviderId    { get; init; }
        public Guid OneDriveProviderId  { get; init; }
    }

    /// <summary>
    /// Tạo DB InMemory với Google và OneDrive, tenant, dept, user.
    /// Dùng SaveChanges (đồng bộ) để giữ nguyên CreatedAt tuỳ chỉnh.
    /// </summary>
    private static TestState SeedFull(
        long googleGranted   = 1 * (1024L * 1024 * 1024),
        long oneDriveGranted = 19 * (1024L * 1024 * 1024),
        long googleCap       = 20 * (1024L * 1024 * 1024),
        long oneDriveCap     = 20 * (1024L * 1024 * 1024))
    {
        var db          = TestDbContextFactory.Create();
        var tenantId    = Guid.NewGuid();
        var deptId      = Guid.NewGuid();
        var userId      = Guid.NewGuid();
        var googleId    = Guid.NewGuid();
        var oneDriveId  = Guid.NewGuid();

        db.StorageProviders.AddRange(
            new StorageProvider { Id = googleId,   Name = "Google",   TotalCapacityBytes = googleCap,   IsActive = true, CreatedAt = GoogleCreatedAt,   ConfigEncrypted = string.Empty },
            new StorageProvider { Id = oneDriveId, Name = "OneDrive", TotalCapacityBytes = oneDriveCap, IsActive = true, CreatedAt = OneDriveCreatedAt, ConfigEncrypted = string.Empty });

        db.Tenants.Add(new Tenant(tenantId, "Acme", "ACME", 0));
        db.Departments.Add(new Department(deptId, tenantId, "IT", "IT"));
        db.Users.Add(new User(tenantId, deptId, "u@x.test", "A", "B", null) { Id = userId });

        // Phân bổ cấp Tenant — CreatedAt được giữ nhờ SaveChanges đồng bộ
        var gAlloc = new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId, OwnerKind = QuotaOwnerKind.Tenant, OwnerId = tenantId,
            StorageProviderId = googleId, GrantedBytes = googleGranted, CreatedAt = GoogleCreatedAt
        };
        gAlloc.RootAllocationId = gAlloc.Id;

        var odAlloc = new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId, OwnerKind = QuotaOwnerKind.Tenant, OwnerId = tenantId,
            StorageProviderId = oneDriveId, GrantedBytes = oneDriveGranted, CreatedAt = OneDriveCreatedAt
        };
        odAlloc.RootAllocationId = odAlloc.Id;

        db.QuotaAllocations.AddRange(gAlloc, odAlloc);
        db.SaveChanges(); // đồng bộ → không ghi đè CreatedAt

        return new TestState
        {
            Db = db, TenantId = tenantId, DepartmentId = deptId, UserId = userId,
            GoogleProviderId = googleId, OneDriveProviderId = oneDriveId
        };
    }

    private static QuotaAllocationService Svc(AppDbContext db) => new(db);

    // ── Tests ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task GrantTenant_TwiceOnSameProvider_MergesIntoOneAllocation()
    {
        var db = TestDbContextFactory.Create();
        var tenantId   = Guid.NewGuid();
        var providerId = Guid.NewGuid();
        db.StorageProviders.Add(new StorageProvider { Id = providerId, Name = "G", TotalCapacityBytes = 20 * GB, IsActive = true, ConfigEncrypted = string.Empty });
        db.Tenants.Add(new Tenant(tenantId, "T", "T1", 0));
        db.SaveChanges();

        var svc = Svc(db);
        await svc.GrantAsync(QuotaOwnerKind.Tenant, tenantId, 4 * GB, providerId, CancellationToken.None);
        await db.SaveChangesAsync();

        var firstCreatedAt = (await db.QuotaAllocations.SingleAsync()).CreatedAt;

        await svc.GrantAsync(QuotaOwnerKind.Tenant, tenantId, 6 * GB, providerId, CancellationToken.None);
        await db.SaveChangesAsync();

        var rows = await db.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.Tenant && a.OwnerId == tenantId)
            .ToListAsync();
        Assert.Single(rows);
        Assert.Equal(10 * GB, rows[0].GrantedBytes);
        Assert.Equal(firstCreatedAt, rows[0].CreatedAt); // CreatedAt không đổi lần thứ hai
    }

    [Fact]
    public async Task GrantTenant_InactiveProvider_Throws()
    {
        var db = TestDbContextFactory.Create();
        var tenantId   = Guid.NewGuid();
        var providerId = Guid.NewGuid();
        db.StorageProviders.Add(new StorageProvider { Id = providerId, Name = "G", TotalCapacityBytes = 20 * GB, IsActive = false, ConfigEncrypted = string.Empty });
        db.Tenants.Add(new Tenant(tenantId, "T", "T1", 0));
        db.SaveChanges();

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => Svc(db).GrantAsync(QuotaOwnerKind.Tenant, tenantId, GB, providerId, CancellationToken.None));
        Assert.Contains("vô hiệu hoá", ex.Message);
    }

    [Fact]
    public async Task GrantTenant_ExceedsProviderAvailable_Throws()
    {
        // cap 10 GB; tenant1 đã cấp 8 GB; tenant2 xin 3 GB → available = 2 GB → lỗi
        var db         = TestDbContextFactory.Create();
        var tenant1Id  = Guid.NewGuid();
        var tenant2Id  = Guid.NewGuid();
        var providerId = Guid.NewGuid();
        db.StorageProviders.Add(new StorageProvider { Id = providerId, Name = "G", TotalCapacityBytes = 10 * GB, IsActive = true, ConfigEncrypted = string.Empty });
        db.Tenants.AddRange(new Tenant(tenant1Id, "T1", "T1", 0), new Tenant(tenant2Id, "T2", "T2", 0));

        var existing = new QuotaAllocation { Id = Guid.NewGuid(), TenantId = tenant1Id, OwnerKind = QuotaOwnerKind.Tenant, OwnerId = tenant1Id, StorageProviderId = providerId, GrantedBytes = 8 * GB };
        existing.RootAllocationId = existing.Id;
        db.QuotaAllocations.Add(existing);
        db.SaveChanges();

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => Svc(db).GrantAsync(QuotaOwnerKind.Tenant, tenant2Id, 3 * GB, providerId, CancellationToken.None));
        Assert.Contains("chỉ còn", ex.Message);
    }

    [Fact]
    public async Task GrantTenant_WithoutProvider_Throws()
    {
        var db = TestDbContextFactory.Create();
        db.Tenants.Add(new Tenant(Guid.NewGuid(), "T", "T1", 0));
        db.SaveChanges();

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => Svc(db).GrantAsync(QuotaOwnerKind.Tenant, Guid.NewGuid(), GB, null, CancellationToken.None));
        Assert.Contains("Tenant phải chọn", ex.Message);
    }

    [Fact]
    public async Task GrantDepartment_SplitsAcrossTenantParts_AndUpdatesAggregates()
    {
        var s   = SeedFull(googleGranted: GB, oneDriveGranted: 19 * GB);
        var svc = Svc(s.Db);

        var change = await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 20 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        Assert.Equal(0, change.OldTotalBytes);
        Assert.Equal(20 * GB, change.NewTotalBytes);

        // 2 phần dept: G 1 GB + OD 19 GB
        var deptRows = await s.Db.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.Department && a.OwnerId == s.DepartmentId)
            .ToListAsync();
        Assert.Equal(2, deptRows.Count);
        Assert.Equal(20 * GB, deptRows.Sum(r => r.GrantedBytes));

        // Department.QuotaBytes đồng bộ
        var dept = await s.Db.Departments.FindAsync(s.DepartmentId);
        Assert.Equal(20 * GB, dept!.QuotaBytes);

        // Tenant AllocatedToChildren tăng
        var tenantRows = await s.Db.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.Tenant && a.OwnerId == s.TenantId)
            .ToListAsync();
        Assert.Equal(20 * GB, tenantRows.Sum(r => r.AllocatedToChildrenBytes));
    }

    [Fact]
    public async Task GrantUser_UsesDepartmentParts_KeepsRootOrder()
    {
        var s   = SeedFull(googleGranted: GB, oneDriveGranted: 19 * GB);
        var svc = Svc(s.Db);

        // Cấp 20 GB cho dept
        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 20 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // Cấp 5 GB cho user
        var change = await svc.GrantAsync(QuotaOwnerKind.User, s.UserId, 5 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        Assert.Equal(5 * GB, change.NewTotalBytes);

        var userRows = await s.Db.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == s.UserId)
            .ToListAsync();
        Assert.Equal(5 * GB, userRows.Sum(r => r.GrantedBytes));

        // UserStorageQuota đồng bộ
        var quota = await s.Db.UserStorageQuotas.FirstOrDefaultAsync(q => q.UserId == s.UserId);
        Assert.NotNull(quota);
        Assert.Equal(5 * GB, quota!.QuotaBytes);
    }

    [Fact]
    public async Task SetTotal_Decrease_TakesLatestFirst_ReturnsBytesToParent()
    {
        // Dept 1 GB Google + 19 GB OneDrive (total 20 GB); SetTotal 10 GB → giảm 10 GB LIFO (OneDrive trước)
        var s   = SeedFull(googleGranted: GB, oneDriveGranted: 19 * GB);
        var svc = Svc(s.Db);

        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 20 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        var change = await svc.SetTotalAsync(QuotaOwnerKind.Department, s.DepartmentId, 10 * GB, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        Assert.Equal(20 * GB, change.OldTotalBytes);
        Assert.Equal(10 * GB, change.NewTotalBytes);

        // LIFO: OneDrive bị giảm trước → 19 → 9
        var deptRows = await s.Db.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.Department && a.OwnerId == s.DepartmentId)
            .ToListAsync();
        var odDeptRow = deptRows.Single(r => r.StorageProviderId == s.OneDriveProviderId);
        Assert.Equal(9 * GB, odDeptRow.GrantedBytes);

        // Phần cha Tenant OneDrive AllocatedToChildren giảm 10 GB
        var odTenantRow = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.Tenant && a.OwnerId == s.TenantId
            && a.StorageProviderId == s.OneDriveProviderId);
        Assert.Equal(9 * GB, odTenantRow.AllocatedToChildrenBytes);
    }

    [Fact]
    public async Task SetTotal_BelowUsed_IsAllowed()
    {
        var s   = SeedFull(googleGranted: 20 * GB, oneDriveGranted: 0);
        var svc = Svc(s.Db);

        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 20 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // Đặt UsedBytes = 15 GB
        var deptRow = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.Department && a.OwnerId == s.DepartmentId);
        deptRow.UsedBytes = 15 * GB;
        await s.Db.SaveChangesAsync();

        // SetTotal 10 GB < UsedBytes 15 GB → phải cho phép
        var change = await svc.SetTotalAsync(QuotaOwnerKind.Department, s.DepartmentId, 10 * GB, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        Assert.Equal(10 * GB, change.NewTotalBytes);
        Assert.Equal(10 * GB, (await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.Department && a.OwnerId == s.DepartmentId)).GrantedBytes);
    }

    [Fact]
    public async Task SetTotal_DepartmentBelowAllocatedToUsers_IsAllowed_NoCascade()
    {
        var s   = SeedFull(googleGranted: 20 * GB, oneDriveGranted: 0);
        var svc = Svc(s.Db);

        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 20 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        await svc.GrantAsync(QuotaOwnerKind.User, s.UserId, 15 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // SetTotal dept 10 GB < AllocatedToChildren 15 GB → cho phép, phần User không đổi
        var change = await svc.SetTotalAsync(QuotaOwnerKind.Department, s.DepartmentId, 10 * GB, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        Assert.Equal(10 * GB, change.NewTotalBytes);

        var userTotal = await s.Db.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == s.UserId)
            .SumAsync(a => a.GrantedBytes);
        Assert.Equal(15 * GB, userTotal);
    }

    [Fact]
    public async Task GrantDepartmentShared_UpdatesSharedQuotaBytes()
    {
        var s   = SeedFull(googleGranted: GB, oneDriveGranted: 19 * GB);
        var svc = Svc(s.Db);

        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 20 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        await svc.GrantAsync(QuotaOwnerKind.DepartmentShared, s.DepartmentId, 5 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        var dept = await s.Db.Departments.FindAsync(s.DepartmentId);
        Assert.Equal(5 * GB, dept!.SharedQuotaBytes);
    }

    [Fact]
    public async Task GrantUser_WhenDepartmentHasNoFreeQuota_ThrowsVietnameseMessage()
    {
        var s   = SeedFull(googleGranted: GB, oneDriveGranted: 0);
        var svc = Svc(s.Db);

        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        await svc.GrantAsync(QuotaOwnerKind.User, s.UserId, GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => svc.GrantAsync(QuotaOwnerKind.User, s.UserId, GB, null, CancellationToken.None));
        Assert.Contains("Cấp trên", ex.Message);
    }

    [Fact]
    public async Task Reduce_MoreThanTotal_ThrowsBusinessRule()
    {
        var s   = SeedFull(googleGranted: 5 * GB, oneDriveGranted: 0);
        var svc = Svc(s.Db);

        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 5 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => svc.ReduceAsync(QuotaOwnerKind.Department, s.DepartmentId, 6 * GB, CancellationToken.None));
        Assert.Contains("vượt quá", ex.Message);
    }

    [Fact]
    public async Task TransferOwner_UserToShared_MergesSameProvider_RepointsFiles_UpdatesAggregates()
    {
        var s   = SeedFull(googleGranted: 10 * GB, oneDriveGranted: 0);
        var svc = Svc(s.Db);

        // Cấp 8 GB cho dept → 5 GB cho user, 3 GB cho DepartmentShared
        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 8 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        await svc.GrantAsync(QuotaOwnerKind.User, s.UserId, 5 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // Cấp 3 GB cho DepartmentShared từ phần Dept còn lại (8 - 5 = 3 GB free)
        await svc.GrantAsync(QuotaOwnerKind.DepartmentShared, s.DepartmentId, 3 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // Thêm file trỏ vào phần User
        var userAlloc = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == s.UserId);
        s.Db.FileEntries.Add(new FileEntry
        {
            Id = Guid.NewGuid(), TenantId = s.TenantId, OwnerId = s.UserId,
            Name = "f.bin", StorageKey = "k", ContentType = "application/octet-stream",
            QuotaAllocationId = userAlloc.Id
        });
        await s.Db.SaveChangesAsync();

        // Chuyển quyền sở hữu User → DepartmentShared
        await svc.TransferOwnerAsync(QuotaOwnerKind.User, s.UserId, QuotaOwnerKind.DepartmentShared, s.DepartmentId, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // User quota = 0
        var userQuota = await s.Db.UserStorageQuotas.FirstOrDefaultAsync(q => q.UserId == s.UserId);
        Assert.NotNull(userQuota);
        Assert.Equal(0, userQuota!.QuotaBytes);

        // DepartmentShared tổng = 3 + 5 = 8 GB
        var dept = await s.Db.Departments.FindAsync(s.DepartmentId);
        Assert.Equal(8 * GB, dept!.SharedQuotaBytes);

        // File đã được trỏ sang phần DepartmentShared
        var sharedAlloc = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.DepartmentShared && a.OwnerId == s.DepartmentId);
        var file = await s.Db.FileEntries.FirstAsync(f => f.OwnerId == s.UserId);
        Assert.Equal(sharedAlloc.Id, file.QuotaAllocationId);

        // Không còn phần User
        Assert.False(await s.Db.QuotaAllocations.AnyAsync(a =>
            a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == s.UserId));
    }

    [Fact]
    public async Task SetTotal_ForTenant_ThrowsBusinessRule()
    {
        var db = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        db.Tenants.Add(new Tenant(tenantId, "T", "T1", 0));
        db.SaveChanges();

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => Svc(db).SetTotalAsync(QuotaOwnerKind.Tenant, tenantId, 5 * GB, CancellationToken.None));
        Assert.Contains("Tenant", ex.Message);
    }

    [Fact]
    public async Task Reduce_UserBelowUsed_GrantedBelowUsed_ParentAllocatedDecreases()
    {
        // User granted 10GB, Used 8GB; ReduceAsync(User, 7GB)
        // → user GrantedBytes == 3GB, UsedBytes vẫn 8GB,
        //   phần Department.AllocatedToChildrenBytes giảm 7GB, UserStorageQuota.QuotaBytes == 3GB.
        var s   = SeedFull(googleGranted: 10 * GB, oneDriveGranted: 0);
        var svc = Svc(s.Db);

        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 10 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        await svc.GrantAsync(QuotaOwnerKind.User, s.UserId, 10 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // Set UsedBytes = 8 GB
        var userAlloc = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == s.UserId);
        userAlloc.UsedBytes = 8 * GB;
        await s.Db.SaveChangesAsync();

        // Giảm 7 GB < UsedBytes 8 GB → phải cho phép
        var change = await svc.ReduceAsync(QuotaOwnerKind.User, s.UserId, 7 * GB, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        Assert.Equal(10 * GB, change.OldTotalBytes);
        Assert.Equal(3 * GB, change.NewTotalBytes);

        var userAllocAfter = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == s.UserId);
        Assert.Equal(3 * GB, userAllocAfter.GrantedBytes);
        Assert.Equal(8 * GB, userAllocAfter.UsedBytes); // UsedBytes không đổi

        // UserStorageQuota.QuotaBytes = 3 GB
        var quota = await s.Db.UserStorageQuotas.FirstOrDefaultAsync(q => q.UserId == s.UserId);
        Assert.NotNull(quota);
        Assert.Equal(3 * GB, quota!.QuotaBytes);

        // Department.AllocatedToChildrenBytes giảm 7 GB → còn 3 GB
        var deptAlloc = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.Department && a.OwnerId == s.DepartmentId);
        Assert.Equal(3 * GB, deptAlloc.AllocatedToChildrenBytes);
    }

    [Fact]
    public async Task Reduce_TenantBelowAllocatedToDepartments_IsAllowed()
    {
        // Tenant 20GB đã chia 20GB cho Department;
        // ReduceAsync(Tenant, 15GB) thành công, Tenant.StorageQuotaBytes == 5GB, phần Department không đổi.
        var s   = SeedFull(googleGranted: 20 * GB, oneDriveGranted: 0);
        var svc = Svc(s.Db);

        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 20 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // Tenant đã chia toàn bộ → ReduceAsync(Tenant, 15 GB) phải cho phép
        var change = await svc.ReduceAsync(QuotaOwnerKind.Tenant, s.TenantId, 15 * GB, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        Assert.Equal(20 * GB, change.OldTotalBytes);
        Assert.Equal(5 * GB, change.NewTotalBytes);

        // Tenant.StorageQuotaBytes = 5 GB
        var tenant = await s.Db.Tenants.FindAsync(s.TenantId);
        Assert.Equal(5 * GB, tenant!.StorageQuotaBytes);

        // Phần Department không đổi
        var deptTotal = await s.Db.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.Department && a.OwnerId == s.DepartmentId)
            .SumAsync(a => a.GrantedBytes);
        Assert.Equal(20 * GB, deptTotal);
    }

    [Fact]
    public async Task Reduce_MoreThanTotalGranted_StillRejected()
    {
        var s   = SeedFull(googleGranted: 5 * GB, oneDriveGranted: 0);
        var svc = Svc(s.Db);

        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 5 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => svc.ReduceAsync(QuotaOwnerKind.Department, s.DepartmentId, 6 * GB, CancellationToken.None));
        Assert.Contains("vượt quá", ex.Message);
    }

    [Fact]
    public async Task Grant_ToChild_WhenParentOverAllocated_Rejected()
    {
        // Dept 10GB đã chia 10GB, giảm Dept còn 5GB;
        // SetTotal(User khác, 1GB) → BusinessRuleException "Cấp trên không còn đủ hạn mức để cấp thêm."
        var s   = SeedFull(googleGranted: 10 * GB, oneDriveGranted: 0);
        var svc = Svc(s.Db);

        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 10 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        await svc.GrantAsync(QuotaOwnerKind.User, s.UserId, 10 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // Giảm Dept còn 5 GB (Dept đã chia 10 GB cho user)
        await svc.SetTotalAsync(QuotaOwnerKind.Department, s.DepartmentId, 5 * GB, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // Tạo user2 và cấp 1 GB → phải thất bại vì Dept free = 5 - 10 = âm (< 0)
        var user2Id = Guid.NewGuid();
        s.Db.Users.Add(new User(s.TenantId, s.DepartmentId, "u2@x.test", "B", "C", null) { Id = user2Id });
        await s.Db.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => svc.GrantAsync(QuotaOwnerKind.User, user2Id, GB, null, CancellationToken.None));
        Assert.Contains("Cấp trên", ex.Message);
    }

    [Fact]
    public async Task TransferOwner_UserToShared_NoExistingPart_ReownsRow()
    {
        var s   = SeedFull(googleGranted: 10 * GB, oneDriveGranted: 0);
        var svc = Svc(s.Db);

        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 10 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        await svc.GrantAsync(QuotaOwnerKind.User, s.UserId, 5 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        var userAllocId = (await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == s.UserId)).Id;

        // DepartmentShared chưa có phần nào → đổi chủ
        await svc.TransferOwnerAsync(QuotaOwnerKind.User, s.UserId, QuotaOwnerKind.DepartmentShared, s.DepartmentId, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // Phần cũ đã đổi owner, không xoá
        var reowned = await s.Db.QuotaAllocations.FindAsync(userAllocId);
        Assert.NotNull(reowned);
        Assert.Equal(QuotaOwnerKind.DepartmentShared, reowned!.OwnerKind);
        Assert.Equal(s.DepartmentId, reowned.OwnerId);
        Assert.Equal(5 * GB, reowned.GrantedBytes);

        // Department.SharedQuotaBytes = 5 GB
        var dept = await s.Db.Departments.FindAsync(s.DepartmentId);
        Assert.Equal(5 * GB, dept!.SharedQuotaBytes);
    }

    // ── Task-1: New tests ────────────────────────────────────────────────────

    /// <summary>
    /// Khi chuyển User → User, UsedBytes của người nhận phải được cập nhật.
    /// </summary>
    [Fact]
    public async Task TransferOwner_UserToUser_SyncsReceiverUsedBytes()
    {
        var s   = SeedFull(googleGranted: 20 * GB, oneDriveGranted: 0);
        var svc = Svc(s.Db);

        // Tạo user B trong cùng phòng ban
        var userBId = Guid.NewGuid();
        s.Db.Users.Add(new User(s.TenantId, s.DepartmentId, "b@x.test", "B", "B", null) { Id = userBId });
        s.Db.SaveChanges();

        // Cấp 20 GB cho dept
        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 20 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // Cấp 5 GB cho user A, 2 GB cho user B
        await svc.GrantAsync(QuotaOwnerKind.User, s.UserId, 5 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        await svc.GrantAsync(QuotaOwnerKind.User, userBId, 2 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // Đặt UsedBytes thủ công
        var aAlloc = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == s.UserId);
        aAlloc.UsedBytes = 3 * GB;

        var bAlloc = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == userBId);
        bAlloc.UsedBytes = 1 * GB;

        // Đảm bảo UserStorageQuota cho B tồn tại
        s.Db.UserStorageQuotas.Add(new UserStorageQuota
        {
            Id = Guid.NewGuid(), UserId = userBId, DepartmentId = s.DepartmentId,
            QuotaBytes = 2 * GB, UsedBytes = 1 * GB
        });
        s.Db.SaveChanges();

        // Chuyển A → B
        await svc.TransferOwnerAsync(QuotaOwnerKind.User, s.UserId, QuotaOwnerKind.User, userBId, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // A: 0/0
        var aQuota = await s.Db.UserStorageQuotas.FirstOrDefaultAsync(q => q.UserId == s.UserId);
        Assert.NotNull(aQuota);
        Assert.Equal(0, aQuota!.QuotaBytes);
        Assert.Equal(0, aQuota.UsedBytes);

        // B: Granted = 7 GB, Used = 4 GB
        var bQuota = await s.Db.UserStorageQuotas.FirstOrDefaultAsync(q => q.UserId == userBId);
        Assert.NotNull(bQuota);
        Assert.Equal(7 * GB, bQuota!.QuotaBytes);
        Assert.Equal(4 * GB, bQuota.UsedBytes);
    }

    /// <summary>
    /// Chuyển quota theo file từ User sang DepartmentShared: Granted/Used giảm ở nguồn, tăng ở đích,
    /// files được trỏ lại, SharedQuotaBytes/SharedUsedBytes cập nhật, AllocatedToChildrenBytes không đổi.
    /// </summary>
    [Fact]
    public async Task MoveFileQuota_UserToShared_MovesGrantedAndUsed_RepointsFiles()
    {
        var s   = SeedFull(googleGranted: 20 * GB, oneDriveGranted: 0);
        var svc = Svc(s.Db);

        // Cấp 20 GB cho dept, 5 GB cho user, 3 GB cho shared
        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 20 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        await svc.GrantAsync(QuotaOwnerKind.User, s.UserId, 5 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        await svc.GrantAsync(QuotaOwnerKind.DepartmentShared, s.DepartmentId, 3 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        var userAlloc = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == s.UserId);
        userAlloc.UsedBytes = 3 * GB;
        s.Db.SaveChanges();

        // Dept AllocatedToChildrenBytes trước
        var deptAllocBefore = (await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.Department && a.OwnerId == s.DepartmentId)).AllocatedToChildrenBytes;

        // Thêm 2 file 0.5 GB
        var f1Id = Guid.NewGuid();
        var f2Id = Guid.NewGuid();
        s.Db.FileEntries.AddRange(
            new FileEntry { Id = f1Id, TenantId = s.TenantId, OwnerId = s.UserId, Name = "f1.bin", StorageKey = "k1", ContentType = "application/octet-stream", SizeBytes = GB / 2, QuotaAllocationId = userAlloc.Id },
            new FileEntry { Id = f2Id, TenantId = s.TenantId, OwnerId = s.UserId, Name = "f2.bin", StorageKey = "k2", ContentType = "application/octet-stream", SizeBytes = GB / 2, QuotaAllocationId = userAlloc.Id });
        s.Db.SaveChanges();

        var moved = await svc.MoveFileQuotaAsync(
            QuotaOwnerKind.User, s.UserId,
            QuotaOwnerKind.DepartmentShared, s.DepartmentId,
            new[] { f1Id, f2Id }, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // Trả về 1 GB
        Assert.Equal(GB, moved);

        // User: Granted 4 GB / Used 2 GB
        var uAlloc = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == s.UserId);
        Assert.Equal(4 * GB, uAlloc.GrantedBytes);
        Assert.Equal(2 * GB, uAlloc.UsedBytes);

        // Shared: Granted 3+1=4 GB / Used 0+1=1 GB
        var sharedAlloc = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.DepartmentShared && a.OwnerId == s.DepartmentId);
        Assert.Equal(4 * GB, sharedAlloc.GrantedBytes);
        Assert.Equal(GB, sharedAlloc.UsedBytes);

        // Files trỏ vào shared
        var f1 = await s.Db.FileEntries.FindAsync(f1Id);
        var f2 = await s.Db.FileEntries.FindAsync(f2Id);
        Assert.Equal(sharedAlloc.Id, f1!.QuotaAllocationId);
        Assert.Equal(sharedAlloc.Id, f2!.QuotaAllocationId);

        // Dept.SharedQuotaBytes/SharedUsedBytes
        var dept = await s.Db.Departments.FindAsync(s.DepartmentId);
        Assert.Equal(4 * GB, dept!.SharedQuotaBytes);
        Assert.Equal(GB, dept.SharedUsedBytes);

        // AllocatedToChildrenBytes của dept không đổi
        var deptAllocAfter = (await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.Department && a.OwnerId == s.DepartmentId)).AllocatedToChildrenBytes;
        Assert.Equal(deptAllocBefore, deptAllocAfter);
    }

    /// <summary>
    /// File không có QuotaAllocationId được bỏ qua, hàm trả về 0, không ném lỗi.
    /// </summary>
    [Fact]
    public async Task MoveFileQuota_FileWithoutAllocation_IsSkipped()
    {
        var s   = SeedFull(googleGranted: 10 * GB, oneDriveGranted: 0);
        var svc = Svc(s.Db);

        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 10 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        await svc.GrantAsync(QuotaOwnerKind.DepartmentShared, s.DepartmentId, 5 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        // File không có QuotaAllocationId
        var fId = Guid.NewGuid();
        s.Db.FileEntries.Add(new FileEntry
        {
            Id = fId, TenantId = s.TenantId, OwnerId = s.UserId, Name = "f.bin",
            StorageKey = "k", ContentType = "application/octet-stream", SizeBytes = GB / 2,
            QuotaAllocationId = null
        });
        s.Db.SaveChanges();

        var moved = await svc.MoveFileQuotaAsync(
            QuotaOwnerKind.User, s.UserId,
            QuotaOwnerKind.DepartmentShared, s.DepartmentId,
            new[] { fId }, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        Assert.Equal(0L, moved);
    }

    /// <summary>
    /// Khi tổng size của các file lớn hơn UsedBytes của phần nguồn, ném BusinessRuleException với HandoverMessages.QuotaInconsistent.
    /// </summary>
    [Fact]
    public async Task MoveFileQuota_BytesExceedSourceUsed_Throws()
    {
        var s   = SeedFull(googleGranted: 20 * GB, oneDriveGranted: 0);
        var svc = Svc(s.Db);

        await svc.GrantAsync(QuotaOwnerKind.Department, s.DepartmentId, 20 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        await svc.GrantAsync(QuotaOwnerKind.User, s.UserId, 5 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        await svc.GrantAsync(QuotaOwnerKind.DepartmentShared, s.DepartmentId, 5 * GB, null, CancellationToken.None);
        await s.Db.SaveChangesAsync();

        var userAlloc = await s.Db.QuotaAllocations.SingleAsync(a =>
            a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == s.UserId);
        // UsedBytes = 1 GB (nhỏ hơn file)
        userAlloc.UsedBytes = GB;
        s.Db.SaveChanges();

        // File 2 GB > UsedBytes 1 GB
        var fId = Guid.NewGuid();
        s.Db.FileEntries.Add(new FileEntry
        {
            Id = fId, TenantId = s.TenantId, OwnerId = s.UserId, Name = "big.bin",
            StorageKey = "k", ContentType = "application/octet-stream", SizeBytes = 2 * GB,
            QuotaAllocationId = userAlloc.Id
        });
        s.Db.SaveChanges();

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            svc.MoveFileQuotaAsync(
                QuotaOwnerKind.User, s.UserId,
                QuotaOwnerKind.DepartmentShared, s.DepartmentId,
                new[] { fId }, CancellationToken.None));

        Assert.Equal(HandoverMessages.QuotaInconsistent, ex.Message);
    }
}
