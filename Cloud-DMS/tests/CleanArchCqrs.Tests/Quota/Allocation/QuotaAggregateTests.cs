using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Application.Features.Quota;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Tests.Quota.Allocation;

/// <summary>
/// Kiểm tra việc duy trì Department.UsedBytes trong reserve/release
/// và tính lại số tổng qua IQuotaAggregateRecalculator.
/// </summary>
public sealed class QuotaAggregateTests
{
    private const long GB = 1024L * 1024 * 1024;

    // ── Helpers ──────────────────────────────────────────────────────────────

    /// <summary>Tạo chuỗi Tenant → Dept → User với đủ allocation.</summary>
    private static (AppDbContext db, Guid tenantId, Guid deptId, Guid userId, Guid providerId,
        Guid tAllocId, Guid dAllocId, Guid uAllocId) SeedUserChain(
            long deptQuota = 1000, long deptUsed = 0,
            long userQuota = 500,  long userUsed = 0,
            long tenantQuota = 10000)
    {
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
        var tenant = new Tenant(tenantId, "T", "T1", 0);
        tenant.StorageQuotaBytes = tenantQuota;
        db.Tenants.Add(tenant);

        var dept = new Department(deptId, tenantId, "IT", "IT");
        dept.QuotaBytes = deptQuota;
        dept.UsedBytes  = deptUsed;
        db.Departments.Add(dept);

        db.Users.Add(new User(tenantId, deptId, "u@x.test", "A", "B", null) { Id = userId });

        var tAlloc = new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId,
            OwnerKind = QuotaOwnerKind.Tenant, OwnerId = tenantId,
            StorageProviderId = providerId, GrantedBytes = tenantQuota
        };
        tAlloc.RootAllocationId = tAlloc.Id;

        var dAlloc = new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId,
            OwnerKind = QuotaOwnerKind.Department, OwnerId = deptId,
            StorageProviderId = providerId, GrantedBytes = deptQuota,
            ParentAllocationId = tAlloc.Id, RootAllocationId = tAlloc.Id
        };

        var uAlloc = new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId,
            OwnerKind = QuotaOwnerKind.User, OwnerId = userId,
            StorageProviderId = providerId, GrantedBytes = userQuota,
            ParentAllocationId = dAlloc.Id, RootAllocationId = tAlloc.Id
        };

        db.QuotaAllocations.AddRange(tAlloc, dAlloc, uAlloc);
        db.UserStorageQuotas.Add(new UserStorageQuota
        {
            Id = Guid.NewGuid(), UserId = userId, DepartmentId = deptId,
            QuotaBytes = userQuota, UsedBytes = userUsed
        });
        db.SaveChanges();

        return (db, tenantId, deptId, userId, providerId, tAlloc.Id, dAlloc.Id, uAlloc.Id);
    }

    // ── Test 1: ReserveAllocation_IncreasesDepartmentUsedBytes ───────────────

    [Fact]
    public async Task ReserveAllocation_IncreasesDepartmentUsedBytes()
    {
        var (db, tenantId, deptId, userId, _, _, _, uAllocId) = SeedUserChain();

        var quota = new UploadQuota(db);
        await quota.ReserveAllocationAsync(uAllocId, 100, CancellationToken.None);

        var dept = await db.Departments.SingleAsync(d => d.Id == deptId);
        Assert.Equal(100, dept.UsedBytes);
    }

    // ── Test 2: ReleaseAllocation_DecreasesDepartmentUsedBytes_ClampedAtZero ─

    [Fact]
    public async Task ReleaseAllocation_DecreasesDepartmentUsedBytes_ClampedAtZero()
    {
        // Seed với UsedBytes đã có sẵn 80
        var (db, _, deptId, _, _, _, dAllocId, uAllocId) =
            SeedUserChain(deptUsed: 80, userUsed: 80);

        // Cập nhật allocation UsedBytes phản ánh dữ liệu seed
        var dAlloc = await db.QuotaAllocations.SingleAsync(a => a.Id == dAllocId);
        dAlloc.UsedBytes = 80;
        var uAlloc = await db.QuotaAllocations.SingleAsync(a => a.Id == uAllocId);
        uAlloc.UsedBytes = 80;
        await db.SaveChangesAsync();

        var quota = new UploadQuota(db);

        // Release 50: UsedBytes 80 → 30
        await quota.ReleaseAllocationAsync(uAllocId, 50, CancellationToken.None);
        var dept = await db.Departments.SingleAsync(d => d.Id == deptId);
        Assert.Equal(30, dept.UsedBytes);

        // Làm mới allocation UsedBytes để release thêm lần 2
        var dAlloc2 = await db.QuotaAllocations.SingleAsync(a => a.Id == dAllocId);
        dAlloc2.UsedBytes = 30;
        var uAlloc2 = await db.QuotaAllocations.SingleAsync(a => a.Id == uAllocId);
        uAlloc2.UsedBytes = 30;
        dept.UsedBytes = 30;
        await db.SaveChangesAsync();

        // Release 100 vượt quá: kẹp ở 0
        await quota.ReleaseAllocationAsync(uAllocId, 100, CancellationToken.None);
        var deptAfter = await db.Departments.SingleAsync(d => d.Id == deptId);
        Assert.Equal(0, deptAfter.UsedBytes);
    }

    // ── Test 3: ReserveAllocation_SharedDrive_IncreasesDepartmentUsedBytes ───

    [Fact]
    public async Task ReserveAllocation_SharedDrive_IncreasesDepartmentUsedBytes()
    {
        var db         = TestDbContextFactory.Create();
        var tenantId   = Guid.NewGuid();
        var deptId     = Guid.NewGuid();
        var providerId = Guid.NewGuid();

        db.StorageProviders.Add(new StorageProvider
        {
            Id = providerId, Name = "P", TotalCapacityBytes = 100 * GB,
            IsActive = true, ConfigEncrypted = string.Empty
        });
        var tenant = new Tenant(tenantId, "T", "T1", 0);
        tenant.StorageQuotaBytes = 10000;
        db.Tenants.Add(tenant);

        var dept = new Department(deptId, tenantId, "IT", "IT");
        dept.QuotaBytes       = 1000;
        dept.SharedQuotaBytes = 500;
        db.Departments.Add(dept);

        var tAlloc = new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId,
            OwnerKind = QuotaOwnerKind.Tenant, OwnerId = tenantId,
            StorageProviderId = providerId, GrantedBytes = 10000
        };
        tAlloc.RootAllocationId = tAlloc.Id;

        var dsAlloc = new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId,
            OwnerKind = QuotaOwnerKind.DepartmentShared, OwnerId = deptId,
            StorageProviderId = providerId, GrantedBytes = 500,
            ParentAllocationId = tAlloc.Id, RootAllocationId = tAlloc.Id
        };

        db.QuotaAllocations.AddRange(tAlloc, dsAlloc);
        db.SaveChanges();

        var quota = new UploadQuota(db);
        await quota.ReserveAllocationAsync(dsAlloc.Id, 200, CancellationToken.None);

        var deptAfter = await db.Departments.SingleAsync(d => d.Id == deptId);
        Assert.Equal(200, deptAfter.SharedUsedBytes);
        Assert.Equal(200, deptAfter.UsedBytes);
    }

    // ── Test 4: ReserveAllocation_WhenDepartmentTotalWouldOverflow_Throws ─────

    [Fact]
    public async Task ReserveAllocation_WhenDepartmentTotalWouldOverflow_Throws()
    {
        // dept.QuotaBytes=100, dept.UsedBytes=95, reserve 10 → vượt hạn mức
        var (db, _, deptId, _, _, _, dAllocId, uAllocId) =
            SeedUserChain(deptQuota: 100, deptUsed: 95, userQuota: 100);

        // Đặt allocation UsedBytes phản ánh seed
        var dAlloc = await db.QuotaAllocations.SingleAsync(a => a.Id == dAllocId);
        dAlloc.UsedBytes = 95;
        await db.SaveChangesAsync();

        var quota = new UploadQuota(db);

        var ex = await Assert.ThrowsAsync<UploadQuotaExceededException>(
            () => quota.ReserveAllocationAsync(uAllocId, 10, CancellationToken.None));

        Assert.Equal(QuotaMessages.Locked, ex.Message);
    }

    // ── Test 5: Recalculate_SetsAggregatesFromAllocationTable ────────────────

    [Fact]
    public async Task Recalculate_SetsAggregatesFromAllocationTable()
    {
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
        var tenant = new Tenant(tenantId, "T", "T1", 0);
        tenant.StorageUsedBytes = 0; // seed lệch
        db.Tenants.Add(tenant);

        var dept = new Department(deptId, tenantId, "IT", "IT");
        dept.UsedBytes       = 0; // seed lệch
        dept.SharedUsedBytes = 0; // seed lệch
        db.Departments.Add(dept);

        db.Users.Add(new User(tenantId, deptId, "u@x.test", "A", "B", null) { Id = userId });
        db.UserStorageQuotas.Add(new UserStorageQuota
        {
            Id = Guid.NewGuid(), UserId = userId, DepartmentId = deptId,
            QuotaBytes = 100, UsedBytes = 0 // seed lệch
        });

        var tAlloc = new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId,
            OwnerKind = QuotaOwnerKind.Tenant, OwnerId = tenantId,
            StorageProviderId = providerId, GrantedBytes = 10000, UsedBytes = 50
        };
        tAlloc.RootAllocationId = tAlloc.Id;

        var dAlloc = new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId,
            OwnerKind = QuotaOwnerKind.Department, OwnerId = deptId,
            StorageProviderId = providerId, GrantedBytes = 1000, UsedBytes = 50,
            ParentAllocationId = tAlloc.Id, RootAllocationId = tAlloc.Id
        };

        var dsAlloc = new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId,
            OwnerKind = QuotaOwnerKind.DepartmentShared, OwnerId = deptId,
            StorageProviderId = providerId, GrantedBytes = 500, UsedBytes = 20,
            ParentAllocationId = tAlloc.Id, RootAllocationId = tAlloc.Id
        };

        var uAlloc = new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId,
            OwnerKind = QuotaOwnerKind.User, OwnerId = userId,
            StorageProviderId = providerId, GrantedBytes = 500, UsedBytes = 30,
            ParentAllocationId = dAlloc.Id, RootAllocationId = tAlloc.Id
        };

        db.QuotaAllocations.AddRange(tAlloc, dAlloc, dsAlloc, uAlloc);
        db.SaveChanges();

        // Chạy recalculator
        var recalculator = new QuotaAggregateRecalculator(db);
        await recalculator.RecalculateAsync(CancellationToken.None);

        var deptAfter   = await db.Departments.SingleAsync(d => d.Id == deptId);
        var tenantAfter = await db.Tenants.SingleAsync(t => t.Id == tenantId);
        var userQuota   = await db.UserStorageQuotas.SingleAsync(q => q.UserId == userId);

        // Department.UsedBytes = Σ phần Department = 50
        Assert.Equal(50, deptAfter.UsedBytes);
        // SharedUsedBytes = Σ phần DepartmentShared = 20
        Assert.Equal(20, deptAfter.SharedUsedBytes);
        // UserStorageQuota.UsedBytes = Σ phần User = 30
        Assert.Equal(30, userQuota.UsedBytes);
        // Tenant.StorageUsedBytes = Σ phần Tenant = 50
        Assert.Equal(50, tenantAfter.StorageUsedBytes);
    }

    [Fact]
    public async Task Recalculator_WhenUserStorageQuotaHasZeroQuotaBytes_SyncsQuotaBytesToPreventConstraintViolation()
    {
        var db = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var providerId = Guid.NewGuid();

        db.UserStorageQuotas.Add(new UserStorageQuota
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            DepartmentId = deptId,
            QuotaBytes = 0, // Inconsistent state: 0 QuotaBytes
            UsedBytes = 0
        });

        var uAlloc = new QuotaAllocation
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            OwnerKind = QuotaOwnerKind.User,
            OwnerId = userId,
            StorageProviderId = providerId,
            GrantedBytes = 1000,
            UsedBytes = 200,
            RootAllocationId = Guid.NewGuid()
        };

        db.QuotaAllocations.Add(uAlloc);
        db.SaveChanges();

        var recalculator = new QuotaAggregateRecalculator(db);
        await recalculator.RecalculateAsync(CancellationToken.None);

        var userQuota = await db.UserStorageQuotas.SingleAsync(q => q.UserId == userId);
        Assert.Equal(200, userQuota.UsedBytes);
        Assert.True(userQuota.QuotaBytes >= userQuota.UsedBytes, "QuotaBytes must be >= UsedBytes to prevent check constraint violation.");
        Assert.Equal(1000, userQuota.QuotaBytes);
    }
}
