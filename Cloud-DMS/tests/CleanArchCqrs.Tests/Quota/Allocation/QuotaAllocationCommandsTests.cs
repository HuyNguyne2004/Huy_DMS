using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.AllocateDepartmentSharedQuota;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.GrantTenantStorageQuota;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.ReduceTenantStorageQuota;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using Microsoft.EntityFrameworkCore;
using Moq;
using CleanArchCqrs.Application.Common.Interfaces;

namespace CleanArchCqrs.Tests.Quota.Allocation;

/// <summary>
/// Unit tests cho các command handler gọi IQuotaAllocationService:
///   - GrantTenantStorageQuotaCommandHandler
///   - ReduceTenantStorageQuotaCommandHandler
///   - AllocateDepartmentSharedQuotaCommandHandler
/// Dùng EF InMemory; mỗi test tạo DB riêng (Guid.NewGuid()).
/// </summary>
public sealed class QuotaAllocationCommandsTests
{
    private const long GB = 1024L * 1024 * 1024;

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static (AppDbContext db, Guid tenantId, Guid providerId) SeedTenantAndProvider(
        long providerCapacity = 100 * 1024L * 1024 * 1024,
        bool providerActive = true)
    {
        var db         = TestDbContextFactory.Create();
        var tenantId   = Guid.NewGuid();
        var providerId = Guid.NewGuid();

        db.StorageProviders.Add(new StorageProvider
        {
            Id = providerId, Name = "Test", TotalCapacityBytes = providerCapacity,
            IsActive = providerActive, ConfigEncrypted = string.Empty
        });
        db.Tenants.Add(new Tenant(tenantId, "Acme", "ACM", 0));
        db.SaveChanges();

        return (db, tenantId, providerId);
    }

    private static GrantTenantStorageQuotaCommandHandler GrantHandler(AppDbContext db) =>
        new(db, new QuotaAllocationService(db),
            new CleanArchCqrs.Application.Features.Drive.Services.ExternalFolderService(db),
            Mock.Of<CleanArchCqrs.Application.Common.Interfaces.IStorageServiceFactory>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<GrantTenantStorageQuotaCommandHandler>.Instance);

    private static ReduceTenantStorageQuotaCommandHandler ReduceHandler(AppDbContext db) =>
        new(db, new QuotaAllocationService(db));

    private static AllocateDepartmentSharedQuotaCommandHandler AllocateHandler(
        AppDbContext db, ICurrentUserService currentUser) =>
        new(db, currentUser, new QuotaAllocationService(db), new QuotaPlacementService(db),
            Moq.Mock.Of<CleanArchCqrs.Application.Features.Quota.Locking.IQuotaLockMonitor>(),
            Mock.Of<IDepartmentAuthority>(a =>
                a.EnsureCanActAsLeadAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()) == Task.FromResult(DepartmentActingRole.Lead)));

    private static ICurrentUserService AsDeptAdmin(Guid userId, Guid? departmentId) =>
        Mock.Of<ICurrentUserService>(c =>
            c.UserId       == userId &&
            c.Role         == "DepartmentAdmin" &&
            c.DepartmentId == departmentId &&
            c.IsAuthenticated == true);

    private static ICurrentUserService AsSysAdmin(Guid userId) =>
        Mock.Of<ICurrentUserService>(c =>
            c.UserId       == userId &&
            c.Role         == "SystemAdmin" &&
            c.IsAuthenticated == true);

    // ── GrantTenantStorageQuotaCommandHandler ────────────────────────────────

    [Fact]
    public async Task Grant_FirstTime_CreatesAllocationRow_AndDtoReflectsNewBytes()
    {
        var (db, tenantId, providerId) = SeedTenantAndProvider();

        var dto = await GrantHandler(db).Handle(
            new GrantTenantStorageQuotaCommand(tenantId, providerId, 10 * GB),
            CancellationToken.None);

        var alloc = await db.QuotaAllocations.SingleAsync();
        Assert.Equal(10 * GB, alloc.GrantedBytes);
        Assert.Equal(QuotaOwnerKind.Tenant, alloc.OwnerKind);
        Assert.Equal(tenantId, alloc.OwnerId);
        Assert.Single(dto.Allocations);
        Assert.Equal(10 * GB, dto.Allocations[0].GrantedBytes);
    }

    [Fact]
    public async Task Grant_Twice_MergesIntoOneAllocation()
    {
        var (db, tenantId, providerId) = SeedTenantAndProvider();

        await GrantHandler(db).Handle(
            new GrantTenantStorageQuotaCommand(tenantId, providerId, 5 * GB),
            CancellationToken.None);

        await GrantHandler(db).Handle(
            new GrantTenantStorageQuotaCommand(tenantId, providerId, 3 * GB),
            CancellationToken.None);

        var rows = await db.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.Tenant && a.OwnerId == tenantId)
            .ToListAsync();

        Assert.Single(rows);
        Assert.Equal(8 * GB, rows[0].GrantedBytes);
    }

    [Fact]
    public async Task Grant_InactiveProvider_ThrowsBusinessRuleException()
    {
        var (db, tenantId, providerId) = SeedTenantAndProvider(providerActive: false);

        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            GrantHandler(db).Handle(
                new GrantTenantStorageQuotaCommand(tenantId, providerId, 5 * GB),
                CancellationToken.None));
    }

    [Fact]
    public async Task Grant_ExceedsProviderCapacity_ThrowsBusinessRuleException()
    {
        var (db, tenantId, providerId) = SeedTenantAndProvider(providerCapacity: 4 * GB);

        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            GrantHandler(db).Handle(
                new GrantTenantStorageQuotaCommand(tenantId, providerId, 5 * GB),
                CancellationToken.None));
    }

    // ── ReduceTenantStorageQuotaCommandHandler ───────────────────────────────

    [Fact]
    public async Task Reduce_AfterGrant_DecreasesGrantedBytes()
    {
        var (db, tenantId, providerId) = SeedTenantAndProvider();

        await GrantHandler(db).Handle(
            new GrantTenantStorageQuotaCommand(tenantId, providerId, 10 * GB),
            CancellationToken.None);

        var dto = await ReduceHandler(db).Handle(
            new ReduceTenantStorageQuotaCommand(tenantId, 3 * GB),
            CancellationToken.None);

        var alloc = await db.QuotaAllocations.SingleAsync();
        Assert.Equal(7 * GB, alloc.GrantedBytes);
        Assert.Single(dto.Allocations);
        Assert.Equal(7 * GB, dto.Allocations[0].GrantedBytes);
    }

    [Fact]
    public async Task Reduce_MoreThanGranted_ThrowsBusinessRuleException()
    {
        var (db, tenantId, providerId) = SeedTenantAndProvider();

        await GrantHandler(db).Handle(
            new GrantTenantStorageQuotaCommand(tenantId, providerId, 5 * GB),
            CancellationToken.None);

        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            ReduceHandler(db).Handle(
                new ReduceTenantStorageQuotaCommand(tenantId, 10 * GB),
                CancellationToken.None));
    }

    // ── AllocateDepartmentSharedQuotaCommandHandler ──────────────────────────

    private static (AppDbContext db, Guid deptAdminId, Guid departmentId) SeedForDeptAdmin()
    {
        var db           = TestDbContextFactory.Create();
        var tenantId     = Guid.NewGuid();
        var departmentId = Guid.NewGuid();
        var deptAdminId  = Guid.NewGuid();
        var providerId   = Guid.NewGuid();

        db.StorageProviders.Add(new StorageProvider
        {
            Id = providerId, Name = "P", TotalCapacityBytes = 100 * GB,
            IsActive = true, ConfigEncrypted = string.Empty
        });
        db.Tenants.Add(new Tenant(tenantId, "T", "T1", 0));
        db.Departments.Add(new Department(departmentId, tenantId, "IT", "IT"));
        db.Users.Add(new User(tenantId, departmentId, "admin@x.test", "A", "B", null) { Id = deptAdminId });

        // Seed tenant allocation → department allocation so DepartmentShared grant can find a parent.
        var tenantAlloc = new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId, OwnerKind = QuotaOwnerKind.Tenant,
            OwnerId = tenantId, StorageProviderId = providerId, GrantedBytes = 50 * GB
        };
        tenantAlloc.RootAllocationId = tenantAlloc.Id;
        db.QuotaAllocations.Add(tenantAlloc);

        // Department allocation is the direct parent for DepartmentShared.
        var deptAlloc = new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId, OwnerKind = QuotaOwnerKind.Department,
            OwnerId = departmentId, StorageProviderId = providerId,
            GrantedBytes = 30 * GB, AllocatedToChildrenBytes = 0,
            ParentAllocationId = tenantAlloc.Id, RootAllocationId = tenantAlloc.Id
        };
        db.QuotaAllocations.Add(deptAlloc);
        // Update parent's AllocatedToChildrenBytes accordingly.
        tenantAlloc.AllocatedToChildrenBytes = 30 * GB;

        db.SaveChanges();

        return (db, deptAdminId, departmentId);
    }

    [Fact]
    public async Task Allocate_ByDepartmentAdmin_SetsDepartmentSharedQuota()
    {
        var (db, deptAdminId, departmentId) = SeedForDeptAdmin();

        var result = await AllocateHandler(db, AsDeptAdmin(deptAdminId, departmentId))
            .Handle(new AllocateDepartmentSharedQuotaCommand(departmentId, 5 * GB), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(5 * GB, result.Value!.SharedQuotaBytes);
    }

    [Fact]
    public async Task Allocate_ByDifferentDepartmentAdmin_Fails()
    {
        var (db, _, departmentId) = SeedForDeptAdmin();
        var otherDeptId = Guid.NewGuid();

        // DeptAdmin của phòng khác — DepartmentAuthority từ chối
        var denyAuth = Mock.Of<IDepartmentAuthority>(a =>
            a.EnsureCanActAsLeadAsync(departmentId, It.IsAny<CancellationToken>()) ==
                Task.FromException<DepartmentActingRole>(
                    new CleanArchCqrs.Application.Features.Drive.Services.DriveAccessDeniedException("Access denied")));

        var handler = new AllocateDepartmentSharedQuotaCommandHandler(
            db,
            AsDeptAdmin(Guid.NewGuid(), otherDeptId),
            new QuotaAllocationService(db),
            new QuotaPlacementService(db),
            Moq.Mock.Of<CleanArchCqrs.Application.Features.Quota.Locking.IQuotaLockMonitor>(),
            denyAuth);

        var result = await handler
            .Handle(new AllocateDepartmentSharedQuotaCommand(departmentId, 5 * GB), CancellationToken.None);

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public async Task Allocate_NotDepartmentAdmin_Fails()
    {
        var (db, _, departmentId) = SeedForDeptAdmin();
        var caller = Mock.Of<ICurrentUserService>(c =>
            c.UserId == Guid.NewGuid() &&
            c.Role   == "Employee" &&
            c.IsAuthenticated == true);

        // Employee không có quyền — DepartmentAuthority từ chối
        var denyAuth = Mock.Of<IDepartmentAuthority>(a =>
            a.EnsureCanActAsLeadAsync(departmentId, It.IsAny<CancellationToken>()) ==
                Task.FromException<DepartmentActingRole>(
                    new CleanArchCqrs.Application.Features.Drive.Services.DriveAccessDeniedException("Access denied")));

        var handler = new AllocateDepartmentSharedQuotaCommandHandler(
            db,
            caller,
            new QuotaAllocationService(db),
            new QuotaPlacementService(db),
            Moq.Mock.Of<CleanArchCqrs.Application.Features.Quota.Locking.IQuotaLockMonitor>(),
            denyAuth);

        var result = await handler
            .Handle(new AllocateDepartmentSharedQuotaCommand(departmentId, 5 * GB), CancellationToken.None);

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public async Task Allocate_NegativeBytes_Fails()
    {
        var (db, deptAdminId, departmentId) = SeedForDeptAdmin();

        var result = await AllocateHandler(db, AsDeptAdmin(deptAdminId, departmentId))
            .Handle(new AllocateDepartmentSharedQuotaCommand(departmentId, -1), CancellationToken.None);

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public async Task Allocate_BySystemAdmin_Succeeds()
    {
        var (db, _, departmentId) = SeedForDeptAdmin();
        var sysAdminId = Guid.NewGuid();

        var result = await AllocateHandler(db, AsSysAdmin(sysAdminId))
            .Handle(new AllocateDepartmentSharedQuotaCommand(departmentId, 10 * GB), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(10 * GB, result.Value!.SharedQuotaBytes);
    }
}
