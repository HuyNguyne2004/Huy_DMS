using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace CleanArchCqrs.Tests.Quota.FolderProvisioning;

/// <summary>
/// Dữ liệu + mock dùng chung cho test tạo folder (T-33..T-36). <see cref="Storage"/> là mock
/// <see cref="IStorageService"/> — KHÔNG gọi Drive/OneDrive thật.
/// </summary>
public sealed class FolderProvisioningTestFixture : IDisposable
{
    public AppDbContext Context { get; } = TestDbContextFactory.Create();
    public Mock<IStorageService> Storage { get; } = new();
    public Mock<IStorageServiceFactory> StorageFactory { get; } = new();
    public StorageProvider Provider { get; }
    public Role TenantAdminRole { get; }
    public Role DepartmentAdminRole { get; }
    public Role EmployeeRole { get; }
    public Role SystemAdminRole { get; }

    public FolderProvisioningTestFixture()
    {
        Provider = new StorageProvider("Drive A", StorageProviderType.GoogleDrive, "enc", 100L * 1024 * 1024 * 1024, 0, null);
        TenantAdminRole = new Role(Guid.NewGuid(), "TenantAdmin", "Tenant admin");
        DepartmentAdminRole = new Role(Guid.NewGuid(), "DepartmentAdmin", "Department admin");
        EmployeeRole = new Role(Guid.NewGuid(), "Employee", "Employee");
        SystemAdminRole = new Role(Guid.NewGuid(), "SystemAdmin", "System admin");
        Context.StorageProviders.Add(Provider);
        Context.Roles.AddRange(TenantAdminRole, DepartmentAdminRole, EmployeeRole, SystemAdminRole);
        Context.SaveChanges();

        StorageFactory.Setup(f => f.CreateService(It.IsAny<StorageProvider>())).Returns(Storage.Object);
    }

    public ExternalFolderService CreateExternalFolderService() => new(Context);

    public AccountFolderProvisioningService CreateService() =>
        new(Context, StorageFactory.Object, CreateExternalFolderService(),
            NullLogger<AccountFolderProvisioningService>.Instance);

    public Tenant SeedTenant(string code = "ACME", bool withProvider = true, string? folderId = null)
    {
        var tenant = new Tenant(Guid.NewGuid(), $"{code} Corp", code, 20L * 1024 * 1024 * 1024)
        {
        };
        Context.Tenants.Add(tenant);
        Context.SaveChanges();

        if (withProvider)
        {
            // Seed QuotaAllocation for the tenant (FIFO entry — used by new ProvisionAsync)
            var allocId = Guid.NewGuid();
            var alloc = new QuotaAllocation
            {
                Id = allocId,
                TenantId = tenant.Id,
                OwnerKind = QuotaOwnerKind.Tenant,
                OwnerId = tenant.Id,
                StorageProviderId = Provider.Id,
                StorageProvider = Provider,
                RootAllocationId = allocId,
                GrantedBytes = 20L * 1024 * 1024 * 1024
            };
            Context.QuotaAllocations.Add(alloc);
            Context.SaveChanges();
        }

        if (folderId != null)
        {
            // Pre-seed ExternalFolder row so ExternalFolderService skips creation for Tenant node
            Context.ExternalFolders.Add(new ExternalFolder
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.Id,
                StorageProviderId = Provider.Id,
                NodeKind = ExternalFolderNodeKind.Tenant,
                NodeId = tenant.Id,
                ExternalFolderId = folderId
            });
            Context.SaveChanges();
        }

        return tenant;
    }

    public Department SeedDepartment(Tenant tenant, string code = "IT", string? folderId = null)
    {
        var department = new Department
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            Name = "Phòng " + code,
            Code = code,
            QuotaBytes = 10L * 1024 * 1024 * 1024,
            IsActive = true
        };
        Context.Departments.Add(department);
        Context.SaveChanges();

        // Phòng ban thật luôn nhận phần quota từ Tenant (SetupDepartment → SetTotalAsync) trước khi tạo folder;
        // ProvisionAsync chọn tài khoản lưu trữ theo phần quota này.
        var tenantAlloc = Context.QuotaAllocations
            .FirstOrDefault(a => a.OwnerKind == QuotaOwnerKind.Tenant && a.OwnerId == tenant.Id);
        if (tenantAlloc != null)
        {
            Context.QuotaAllocations.Add(new QuotaAllocation
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.Id,
                OwnerKind = QuotaOwnerKind.Department,
                OwnerId = department.Id,
                StorageProviderId = tenantAlloc.StorageProviderId,
                ParentAllocationId = tenantAlloc.Id,
                RootAllocationId = tenantAlloc.RootAllocationId,
                GrantedBytes = department.QuotaBytes
            });
            tenantAlloc.AllocatedToChildrenBytes += department.QuotaBytes;
            Context.SaveChanges();
        }

        if (folderId != null)
        {
            // Pre-seed ExternalFolder row for Department node
            Context.ExternalFolders.Add(new ExternalFolder
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.Id,
                StorageProviderId = Provider.Id,
                NodeKind = ExternalFolderNodeKind.Department,
                NodeId = department.Id,
                ExternalFolderId = folderId
            });
            Context.SaveChanges();
        }

        return department;
    }

    public User SeedUser(Tenant? tenant, Department? department, Role role,
        CleanArchCqrs.Domain.Enums.UserProvisioningState state = CleanArchCqrs.Domain.Enums.UserProvisioningState.Ready)
    {
        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = $"{Guid.NewGuid():N}@acme.com",
            FirstName = "An",
            LastName = "Nguyen",
            TenantId = tenant?.Id,
            DepartmentId = department?.Id,
            ProvisioningState = state
        };
        user.UserRoles.Add(new UserRole(Guid.NewGuid(), user.Id, role.Id));
        Context.Users.Add(user);
        Context.SaveChanges();
        return user;
    }

    public void Dispose() => Context.Dispose();
}
