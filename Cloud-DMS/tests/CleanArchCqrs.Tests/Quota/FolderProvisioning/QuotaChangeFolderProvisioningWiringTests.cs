using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.AllocateDepartmentSharedQuota;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.AllocateUserStorageQuota;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Locking;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Application.Features.SystemAdmin.Services;
using CleanArchCqrs.Application.Features.TenantAdmin.Commands.AllocateDepartmentStorageQuota;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Moq;

namespace CleanArchCqrs.Tests.Quota.FolderProvisioning;

/// <summary>
/// Sau khi cấp/đổi quota thành công, handler phải gọi tạo folder trên tài khoản lưu trữ mới của chủ sở hữu
/// (ví dụ phần tăng thêm lấy từ OneDrive). Thất bại thì không gọi.
/// </summary>
public sealed class QuotaChangeFolderProvisioningWiringTests
{
    private const long GB = 1024L * 1024 * 1024;

    private sealed record Seed(AppDbContext Db, Guid TenantId, Guid DeptId, Guid AdminId, Guid EmployeeId);

    private static Seed SeedDept()
    {
        var db = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var providerId = Guid.NewGuid();
        var roleId = Guid.NewGuid();

        db.Roles.Add(new Role { Id = roleId, Name = "DepartmentAdmin" });
        db.StorageProviders.Add(new StorageProvider
        {
            Id = providerId, Name = "P", TotalCapacityBytes = 100 * GB, IsActive = true, ConfigEncrypted = string.Empty
        });
        db.Tenants.Add(new Tenant(tenantId, "T", "T1", 100 * GB));
        db.Departments.Add(new Department(deptId, tenantId, "IT", "IT"));
        db.Users.Add(new User(tenantId, deptId, "admin@t.com", "A", "B", null) { Id = adminId });
        db.Users.Add(new User(tenantId, deptId, "emp@t.com", "E", "F", null) { Id = employeeId });
        db.UserRoles.Add(new UserRole { UserId = adminId, RoleId = roleId });
        db.UserStorageQuotas.Add(new UserStorageQuota { Id = Guid.NewGuid(), UserId = employeeId, DepartmentId = deptId });

        var tenantAlloc = new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId, OwnerKind = QuotaOwnerKind.Tenant,
            OwnerId = tenantId, StorageProviderId = providerId, GrantedBytes = 50 * GB,
            AllocatedToChildrenBytes = 30 * GB
        };
        tenantAlloc.RootAllocationId = tenantAlloc.Id;
        db.QuotaAllocations.Add(tenantAlloc);
        db.QuotaAllocations.Add(new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId, OwnerKind = QuotaOwnerKind.Department,
            OwnerId = deptId, StorageProviderId = providerId, GrantedBytes = 30 * GB,
            ParentAllocationId = tenantAlloc.Id, RootAllocationId = tenantAlloc.Id
        });
        db.SaveChanges();
        return new Seed(db, tenantId, deptId, adminId, employeeId);
    }

    private static IQuotaLockMonitor LockMonitor()
    {
        var m = new Mock<IQuotaLockMonitor>();
        m.Setup(x => x.ReevaluateAsync(It.IsAny<LockReevaluation>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LockReevaluationResult(new HashSet<Guid>()));
        return m.Object;
    }

    private static ICurrentUserService DeptAdmin(Seed s) => Mock.Of<ICurrentUserService>(c =>
        c.UserId == s.AdminId && c.Role == "DepartmentAdmin" && c.DepartmentId == s.DeptId && c.IsAuthenticated == true);

    [Fact]
    public async Task AllocateDepartmentQuota_Success_EnsuresDepartmentFolders()
    {
        var s = SeedDept();
        var provisioning = new Mock<IAccountFolderProvisioningService>();
        var sysAdmin = Mock.Of<ICurrentUserService>(c => c.Role == "SystemAdmin" && c.UserId == Guid.NewGuid());

        var handler = new AllocateDepartmentStorageQuotaCommandHandler(
            s.Db, sysAdmin, new QuotaAllocationService(s.Db), LockMonitor(), provisioning.Object);

        var result = await handler.Handle(
            new AllocateDepartmentStorageQuotaCommand(s.TenantId, s.DeptId, 40 * GB), CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.Error);
        provisioning.Verify(p => p.EnsureQuotaOwnerFoldersAsync(QuotaOwnerKind.Department, s.DeptId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AllocateDepartmentQuota_Failure_DoesNotProvision()
    {
        var s = SeedDept();
        var provisioning = new Mock<IAccountFolderProvisioningService>();
        var sysAdmin = Mock.Of<ICurrentUserService>(c => c.Role == "SystemAdmin" && c.UserId == Guid.NewGuid());

        var handler = new AllocateDepartmentStorageQuotaCommandHandler(
            s.Db, sysAdmin, new QuotaAllocationService(s.Db), LockMonitor(), provisioning.Object);

        var result = await handler.Handle(
            new AllocateDepartmentStorageQuotaCommand(s.TenantId, Guid.NewGuid(), 40 * GB), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        provisioning.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AllocateUserQuota_Success_EnsuresUserFolders()
    {
        var s = SeedDept();
        var provisioning = new Mock<IAccountFolderProvisioningService>();

        var handler = new AllocateUserStorageQuotaCommandHandler(
            s.Db, DeptAdmin(s), new QuotaAllocationService(s.Db), LockMonitor(),
            folderProvisioning: provisioning.Object);

        var result = await handler.Handle(
            new AllocateUserStorageQuotaCommand(s.DeptId, s.EmployeeId, 5 * GB), CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.Error);
        provisioning.Verify(p => p.EnsureQuotaOwnerFoldersAsync(QuotaOwnerKind.User, s.EmployeeId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AllocateDepartmentSharedQuota_Success_EnsuresSharedFolders()
    {
        var s = SeedDept();
        var provisioning = new Mock<IAccountFolderProvisioningService>();

        var handler = new AllocateDepartmentSharedQuotaCommandHandler(
            s.Db, DeptAdmin(s), new QuotaAllocationService(s.Db),
            new QuotaPlacementService(s.Db, Mock.Of<IStorageProviderAlertMonitor>(), Mock.Of<IQuotaRehomeService>()),
            LockMonitor(), folderProvisioning: provisioning.Object);

        var result = await handler.Handle(new AllocateDepartmentSharedQuotaCommand(s.DeptId, 5 * GB), CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.Error);
        provisioning.Verify(p => p.EnsureQuotaOwnerFoldersAsync(QuotaOwnerKind.DepartmentShared, s.DeptId, It.IsAny<CancellationToken>()), Times.Once);
    }
}
