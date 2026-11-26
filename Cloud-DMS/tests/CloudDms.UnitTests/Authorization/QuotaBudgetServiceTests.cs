namespace CloudDms.UnitTests.Authorization;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Services;
using CleanArchCqrs.Domain.Entities;
using MockQueryable.Moq;
using Moq;
using Xunit;

public class QuotaBudgetServiceTests
{
    [Fact]
    public async Task ValidateDepartmentQuotaAllocationAsync_WhenExceedsTenantQuota_ShouldReturnFailure()
    {
        var tenantId = Guid.NewGuid();
        var tenant = new Tenant(tenantId, "Acme", "ACME", 100 * 1024 * 1024L); // 100MB
        var dept1 = new Department(Guid.NewGuid(), tenantId, "IT", "IT") { QuotaBytes = 60 * 1024 * 1024L };
        var depts = new List<Department> { dept1 }.BuildMockDbSet();

        var dbMock = new Mock<IApplicationDbContext>();
        dbMock.Setup(d => d.Departments).Returns(depts.Object);

        var service = new QuotaBudgetService(dbMock.Object);
        var result = await service.CanAllocateDepartmentQuotaAsync(tenant, requestedQuotaBytes: 50 * 1024 * 1024L, excludingDepartmentId: null, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Contains("vượt quá hạn mức", result.ErrorMessage);
    }

    [Fact]
    public async Task ValidateDepartmentQuotaAllocationAsync_WhenWithinTenantQuota_ShouldReturnSuccess()
    {
        var tenantId = Guid.NewGuid();
        var tenant = new Tenant(tenantId, "Acme", "ACME", 100 * 1024 * 1024L); // 100MB
        var dept1 = new Department(Guid.NewGuid(), tenantId, "IT", "IT") { QuotaBytes = 40 * 1024 * 1024L };
        var depts = new List<Department> { dept1 }.BuildMockDbSet();

        var dbMock = new Mock<IApplicationDbContext>();
        dbMock.Setup(d => d.Departments).Returns(depts.Object);

        var service = new QuotaBudgetService(dbMock.Object);
        var result = await service.CanAllocateDepartmentQuotaAsync(tenant, requestedQuotaBytes: 50 * 1024 * 1024L, excludingDepartmentId: null, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(10 * 1024 * 1024L, result.AvailableBytes);
    }

    [Fact]
    public async Task ValidateDepartmentQuotaAllocationAsync_WhenUpdatingExistingDepartment_ShouldExcludeCurrentAllocation()
    {
        var tenantId = Guid.NewGuid();
        var tenant = new Tenant(tenantId, "Acme", "ACME", 100 * 1024 * 1024L);
        var deptId = Guid.NewGuid();
        var dept1 = new Department(deptId, tenantId, "IT", "IT") { QuotaBytes = 60 * 1024 * 1024L };
        var depts = new List<Department> { dept1 }.BuildMockDbSet();

        var dbMock = new Mock<IApplicationDbContext>();
        dbMock.Setup(d => d.Departments).Returns(depts.Object);

        var service = new QuotaBudgetService(dbMock.Object);
        // Updating dept1 from 60MB to 70MB: should be allowed because remaining without dept1 is 100MB
        var result = await service.CanAllocateDepartmentQuotaAsync(tenant, requestedQuotaBytes: 70 * 1024 * 1024L, excludingDepartmentId: deptId, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(30 * 1024 * 1024L, result.AvailableBytes);
    }

    [Fact]
    public async Task ValidateUserQuotaAllocationAsync_WhenExceedsDepartmentQuota_ShouldReturnFailure()
    {
        var deptId = Guid.NewGuid();
        var dept = new Department(deptId, Guid.NewGuid(), "IT", "IT") { QuotaBytes = 50 * 1024 * 1024L };
        var quota1 = new UserStorageQuota { UserId = Guid.NewGuid(), DepartmentId = deptId, QuotaBytes = 30 * 1024 * 1024L };
        var quotas = new List<UserStorageQuota> { quota1 }.BuildMockDbSet();

        var dbMock = new Mock<IApplicationDbContext>();
        dbMock.Setup(d => d.UserStorageQuotas).Returns(quotas.Object);

        var service = new QuotaBudgetService(dbMock.Object);
        var result = await service.CanAllocateUserQuotaAsync(dept, requestedQuotaBytes: 30 * 1024 * 1024L, excludingUserId: null, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Contains("vượt quá hạn mức", result.ErrorMessage);
    }

    [Fact]
    public async Task ValidateUserQuotaAllocationAsync_WhenWithinDepartmentQuota_ShouldReturnSuccess()
    {
        var deptId = Guid.NewGuid();
        var dept = new Department(deptId, Guid.NewGuid(), "IT", "IT") { QuotaBytes = 50 * 1024 * 1024L };
        var quota1 = new UserStorageQuota { UserId = Guid.NewGuid(), DepartmentId = deptId, QuotaBytes = 20 * 1024 * 1024L };
        var quotas = new List<UserStorageQuota> { quota1 }.BuildMockDbSet();

        var dbMock = new Mock<IApplicationDbContext>();
        dbMock.Setup(d => d.UserStorageQuotas).Returns(quotas.Object);

        var service = new QuotaBudgetService(dbMock.Object);
        var result = await service.CanAllocateUserQuotaAsync(dept, requestedQuotaBytes: 25 * 1024 * 1024L, excludingUserId: null, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(5 * 1024 * 1024L, result.AvailableBytes);
    }
}
