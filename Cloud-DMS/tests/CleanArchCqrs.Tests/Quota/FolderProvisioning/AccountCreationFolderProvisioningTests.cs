using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.CreateEmployee;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.SetupDepartment;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.CreateTenantAdmin;
using CleanArchCqrs.Application.Features.TenantAdmin.Commands.CreateDepartmentAdmin;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Tests.Quota.FolderProvisioning;

/// <summary>
/// T-34: tạo TenantAdmin/DepartmentAdmin/Employee → folder đúng tên/đúng cha, lưu trong ExternalFolders;
/// storage lỗi → account vẫn tạo, Success, ProvisioningState = Failed. Storage là mock (không gọi API thật).
/// </summary>
public class AccountCreationFolderProvisioningTests : IDisposable
{
    private readonly FolderProvisioningTestFixture _f = new();
    private readonly Mock<IPasswordHasher> _hasher = new();
    private readonly Mock<IEmailService> _email = new();
    private readonly Mock<ICurrentUserService> _currentUser = new();

    public AccountCreationFolderProvisioningTests()
    {
        _hasher.Setup(h => h.HashPassword(It.IsAny<string>())).Returns("hashed");
        _currentUser.Setup(c => c.UserId).Returns(Guid.NewGuid());
    }

    public void Dispose() => _f.Dispose();

    private void StorageReturns(string folderName, string? parentId, string createdId) =>
        _f.Storage.Setup(s => s.CreateFolderAsync(folderName, parentId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(createdId);

    private void StorageThrows() =>
        _f.Storage.Setup(s => s.CreateFolderAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Drive API unavailable"));

    private async Task<ExternalFolder?> FindExternalFolder(ExternalFolderNodeKind kind, Guid nodeId) =>
        await _f.Context.ExternalFolders.AsNoTracking()
            .FirstOrDefaultAsync(r => r.NodeKind == kind && r.NodeId == nodeId);

    // ---------------- TenantAdmin (CreateTenantAdminCommandHandler) ----------------

    private CreateTenantAdminCommandHandler CreateUserHandler() =>
        new(_f.Context, _email.Object, _currentUser.Object, _f.CreateService(),
            new QuotaAllocationService(_f.Context));

    private CreateTenantAdminCommand NewTenantAdminCommand(Guid? providerId) => new()
    {
        Email = "tenant-admin@acme.com",
        Password = "P@ssw0rd123",
        FirstName = "Tenant",
        LastName = "Admin",
        TenantName = "Acme Corp",
        StorageProviderId = providerId
    };

    [Fact]
    public async Task CreateTenantAdmin_CreatesTenantFolderAtRoot_StoredInExternalFolders()
    {
        // "Acme Corp" → code = "ACMECORP"
        StorageReturns("ACMECORP", null, "drive-tenant-folder");

        var result = await CreateUserHandler().Handle(NewTenantAdminCommand(_f.Provider.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var tenant = await _f.Context.Tenants.AsNoTracking().SingleAsync(t => t.Code == "ACMECORP");
        var tenantRow = await FindExternalFolder(ExternalFolderNodeKind.Tenant, tenant.Id);
        tenantRow.Should().NotBeNull();
        tenantRow!.ExternalFolderId.Should().Be("drive-tenant-folder");

        var user = await _f.Context.Users.AsNoTracking().SingleAsync(u => u.Id == result.Value!.Id);
        user.ProvisioningState.Should().Be(UserProvisioningState.Ready);
        _f.Storage.Verify(s => s.CreateFolderAsync("ACMECORP", null, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CreateTenantAdmin_StorageThrows_AccountStillCreated_Success_MarkedFailed()
    {
        StorageThrows();

        var result = await CreateUserHandler().Handle(NewTenantAdminCommand(_f.Provider.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var user = await _f.Context.Users.AsNoTracking().SingleAsync(u => u.Id == result.Value!.Id);
        user.ProvisioningState.Should().Be(UserProvisioningState.Failed);
        (await _f.Context.ExternalFolders.AnyAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task CreateTenantAdmin_TenantWithoutProvider_SkipsFolder_NoError()
    {
        var result = await CreateUserHandler().Handle(NewTenantAdminCommand(null), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _f.StorageFactory.Verify(f => f.CreateService(It.IsAny<StorageProvider>()), Times.Never);
        var user = await _f.Context.Users.AsNoTracking().SingleAsync(u => u.Id == result.Value!.Id);
        user.ProvisioningState.Should().Be(UserProvisioningState.Ready);
    }

    // ---------------- DepartmentAdmin (CreateDepartmentAdminCommandHandler + SetupDepartment) ----------------

    private CreateDepartmentAdminCommandHandler CreateDeptAdminHandler() =>
        new(_f.Context, _email.Object, _currentUser.Object, _f.CreateService(),
            Mock.Of<Microsoft.Extensions.Logging.ILogger<CreateDepartmentAdminCommandHandler>>());

    [Fact]
    public async Task CreateDepartmentAdmin_WithDepartment_CreatesUserRootAndSharedRoot()
    {
        var tenant = _f.SeedTenant("ACME", folderId: "tenant-folder");
        var department = _f.SeedDepartment(tenant, "IT");

        // DeptAdmin provisioning: EnsureFolderAsync(UserRoot) + EnsureFolderAsync(DeptSharedRoot)
        // Both need Dept first, then their own name under it.
        // Dept folder: "ACME-IT" under "tenant-folder"
        _f.Storage.Setup(s => s.CreateFolderAsync("ACME-IT", "tenant-folder", It.IsAny<CancellationToken>()))
            .ReturnsAsync("dept-folder");
        // UserRoot: "ACME-IT-{userId:N}" under "dept-folder" — userId unknown before creation
        _f.Storage.Setup(s => s.CreateFolderAsync(It.Is<string>(n => n.StartsWith("ACME-IT-") && n != "ACME-IT-shared"), "dept-folder", It.IsAny<CancellationToken>()))
            .ReturnsAsync("user-root-folder");
        // SharedRoot: "ACME-IT-shared" under "dept-folder"
        StorageReturns("ACME-IT-shared", "dept-folder", "shared-root-folder");

        var result = await CreateDeptAdminHandler().Handle(new CreateDepartmentAdminCommand
        {
            TenantId = tenant.Id,
            DepartmentId = department.Id,
            Email = "lead@acme.com",
            FirstName = "Lead",
            LastName = "IT"
        }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var userId = result.Value!.Id;

        // Department ExternalFolder row should exist
        var deptRow = await FindExternalFolder(ExternalFolderNodeKind.Department, department.Id);
        deptRow.Should().NotBeNull();
        deptRow!.ExternalFolderId.Should().Be("dept-folder");

        // UserRoot row
        var userRootRow = await FindExternalFolder(ExternalFolderNodeKind.UserRoot, userId);
        userRootRow.Should().NotBeNull();
        userRootRow!.ExternalFolderId.Should().Be("user-root-folder");

        // SharedRoot row
        var sharedRow = await FindExternalFolder(ExternalFolderNodeKind.DepartmentSharedRoot, department.Id);
        sharedRow.Should().NotBeNull();
        sharedRow!.ExternalFolderId.Should().Be("shared-root-folder");

        var user = await _f.Context.Users.AsNoTracking().SingleAsync(u => u.Id == userId);
        user.ProvisioningState.Should().Be(UserProvisioningState.Ready);
    }

    [Fact]
    public async Task CreateDepartmentAdmin_SelfSetupWithoutDepartment_DoesNotCallStorage()
    {
        var tenant = _f.SeedTenant("ACME", folderId: "tenant-folder");

        var result = await CreateDeptAdminHandler().Handle(new CreateDepartmentAdminCommand
        {
            TenantId = tenant.Id,
            DepartmentId = null,
            Email = "lead@acme.com",
            FirstName = "Lead",
            LastName = "Pending",
            StorageQuotaBytes = 1024
        }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _f.StorageFactory.Verify(f => f.CreateService(It.IsAny<StorageProvider>()), Times.Never);
    }

    [Fact]
    public async Task CreateDepartmentAdmin_StorageThrows_AccountStillCreated_Success_MarkedFailed()
    {
        var tenant = _f.SeedTenant("ACME", folderId: "tenant-folder");
        var department = _f.SeedDepartment(tenant, "IT");
        StorageThrows();

        var result = await CreateDeptAdminHandler().Handle(new CreateDepartmentAdminCommand
        {
            TenantId = tenant.Id,
            DepartmentId = department.Id,
            Email = "lead@acme.com",
            FirstName = "Lead",
            LastName = "IT"
        }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var user = await _f.Context.Users.AsNoTracking().SingleAsync(u => u.Id == result.Value!.Id);
        user.ProvisioningState.Should().Be(UserProvisioningState.Failed);
    }

    [Fact]
    public async Task SetupDepartment_SelfSetup_CreatesUserRootAndSharedRootWhenDeptBorn()
    {
        var tenant = _f.SeedTenant("ACME", folderId: "tenant-folder");
        var admin = _f.SeedUser(tenant, null, _f.DepartmentAdminRole);
        _f.Context.UserStorageQuotas.Add(new UserStorageQuota
        {
            Id = Guid.NewGuid(), UserId = admin.Id, QuotaBytes = 5L * 1024 * 1024 * 1024
        });
        await _f.Context.SaveChangesAsync();
        _currentUser.Setup(c => c.UserId).Returns(admin.Id);
        _currentUser.Setup(c => c.TenantId).Returns(tenant.Id);

        _f.Storage.Setup(s => s.CreateFolderAsync("ACME-HR", "tenant-folder", It.IsAny<CancellationToken>()))
            .ReturnsAsync("hr-folder");
        _f.Storage.Setup(s => s.CreateFolderAsync(It.Is<string>(n => n.StartsWith("ACME-HR-") && n != "ACME-HR-shared"), "hr-folder", It.IsAny<CancellationToken>()))
            .ReturnsAsync("admin-root-folder");
        _f.Storage.Setup(s => s.CreateFolderAsync("ACME-HR-shared", "hr-folder", It.IsAny<CancellationToken>()))
            .ReturnsAsync("shared-root-folder");

        var handler = new SetupDepartmentCommandHandler(_f.Context, _currentUser.Object, _f.CreateService(),
            new QuotaAllocationService(_f.Context),
            new PendingQuotaRequestCanceller(_f.Context), Mock.Of<IQuotaNotificationService>());
        var result = await handler.Handle(new SetupDepartmentCommand { Name = "Nhân sự", Code = "hr" }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var deptId = result.Value!.Id;
        var deptRow = await FindExternalFolder(ExternalFolderNodeKind.Department, deptId);
        deptRow.Should().NotBeNull("dept folder should be created");
        deptRow!.ExternalFolderId.Should().Be("hr-folder");

        var sharedRow = await FindExternalFolder(ExternalFolderNodeKind.DepartmentSharedRoot, deptId);
        sharedRow.Should().NotBeNull("shared root should be created for dept admin");
    }

    // ---------------- Employee (CreateEmployeeCommandHandler) ----------------

    private CreateEmployeeCommandHandler CreateEmployeeHandler() =>
        new(_f.Context, _email.Object, _currentUser.Object, _f.CreateService(),
            Mock.Of<CleanArchCqrs.Application.Features.Quota.Allocation.IQuotaAllocationService>(),
            Mock.Of<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>(),
            Mock.Of<Microsoft.Extensions.Logging.ILogger<CreateEmployeeCommandHandler>>());

    [Fact]
    public async Task CreateEmployee_CreatesUserRootUnderDeptFolder_StoredInExternalFolders()
    {
        var tenant = _f.SeedTenant("ACME", folderId: "tenant-folder");
        var department = _f.SeedDepartment(tenant, "IT", folderId: "dept-folder");
        _currentUser.Setup(c => c.Role).Returns("SystemAdmin");
        _f.Storage.Setup(s => s.CreateFolderAsync(It.IsAny<string>(), "dept-folder", It.IsAny<CancellationToken>()))
            .ReturnsAsync("user-root-folder");

        var result = await CreateEmployeeHandler().Handle(new CreateEmployeeCommand
        {
            DepartmentId = department.Id,
            Email = "emp@acme.com",
            FirstName = "Binh",
            LastName = "Tran",
            Password = "P@ssw0rd123"
        }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var userId = result.Value!.User.Id;
        var userRootRow = await FindExternalFolder(ExternalFolderNodeKind.UserRoot, userId);
        userRootRow.Should().NotBeNull();
        userRootRow!.ExternalFolderId.Should().Be("user-root-folder");

        var user = await _f.Context.Users.AsNoTracking().SingleAsync(u => u.Id == userId);
        user.ProvisioningState.Should().Be(UserProvisioningState.Ready);
        _f.Storage.Verify(s => s.CreateFolderAsync($"ACME-IT-{userId:N}", "dept-folder", It.IsAny<CancellationToken>()), Times.Once);
        // Tên folder không chứa tên hiển thị
        _f.Storage.Verify(s => s.CreateFolderAsync(It.Is<string>(n => n.Contains("Binh") || n.Contains("Tran")),
            It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CreateEmployee_DepartmentFolderMissing_CreatesChainTenantDeptUserRoot()
    {
        var tenant = _f.SeedTenant("ACME");
        var department = _f.SeedDepartment(tenant, "IT");
        _currentUser.Setup(c => c.Role).Returns("SystemAdmin");
        StorageReturns("ACME", null, "tenant-folder");
        StorageReturns("ACME-IT", "tenant-folder", "dept-folder");
        _f.Storage.Setup(s => s.CreateFolderAsync(It.Is<string>(n => n.StartsWith("ACME-IT-")), "dept-folder", It.IsAny<CancellationToken>()))
            .ReturnsAsync("user-root-folder");

        var result = await CreateEmployeeHandler().Handle(new CreateEmployeeCommand
        {
            DepartmentId = department.Id, Email = "emp@acme.com", FirstName = "Binh", LastName = "Tran", Password = "x"
        }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var tenantRow = await FindExternalFolder(ExternalFolderNodeKind.Tenant, tenant.Id);
        var deptRow = await FindExternalFolder(ExternalFolderNodeKind.Department, department.Id);
        var userRootRow = await FindExternalFolder(ExternalFolderNodeKind.UserRoot, result.Value!.User.Id);
        tenantRow.Should().NotBeNull();
        tenantRow!.ExternalFolderId.Should().Be("tenant-folder");
        deptRow.Should().NotBeNull();
        deptRow!.ExternalFolderId.Should().Be("dept-folder");
        userRootRow.Should().NotBeNull();
        userRootRow!.ExternalFolderId.Should().Be("user-root-folder");
    }

    [Fact]
    public async Task CreateEmployee_StorageThrows_AccountStillCreated_Success_MarkedFailed()
    {
        var tenant = _f.SeedTenant("ACME", folderId: "tenant-folder");
        var department = _f.SeedDepartment(tenant, "IT", folderId: "dept-folder");
        _currentUser.Setup(c => c.Role).Returns("SystemAdmin");
        StorageThrows();

        var result = await CreateEmployeeHandler().Handle(new CreateEmployeeCommand
        {
            DepartmentId = department.Id, Email = "emp@acme.com", FirstName = "Binh", LastName = "Tran", Password = "x"
        }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var user = await _f.Context.Users.AsNoTracking().SingleAsync(u => u.Id == result.Value!.User.Id);
        user.ProvisioningState.Should().Be(UserProvisioningState.Failed);
        // Quota = null (0) nên QuotaAllocationService không được gọi → UserStorageQuota không tồn tại.
        (await _f.Context.UserStorageQuotas.AnyAsync(q => q.UserId == user.Id)).Should().BeFalse();
    }

    // ---------------- New tests required by Task 5 spec ----------------

    [Fact]
    public async Task Provision_DepartmentAdmin_CreatesUserRootAndSharedRoot()
    {
        var tenant = _f.SeedTenant("ACME", folderId: "tenant-folder");
        var dept = _f.SeedDepartment(tenant, "IT", folderId: "dept-folder");
        var admin = _f.SeedUser(tenant, dept, _f.DepartmentAdminRole);

        _f.Storage.Setup(s => s.CreateFolderAsync(It.Is<string>(n => n.StartsWith("ACME-IT-") && n != "ACME-IT-shared"), "dept-folder", It.IsAny<CancellationToken>()))
            .ReturnsAsync("user-root-id");
        StorageReturns("ACME-IT-shared", "dept-folder", "shared-root-id");

        var outcome = await _f.CreateService().ProvisionAsync(admin.Id, CancellationToken.None);

        outcome.Should().Be(FolderProvisioningOutcome.Ready);
        (await FindExternalFolder(ExternalFolderNodeKind.UserRoot, admin.Id))!.ExternalFolderId.Should().Be("user-root-id");
        (await FindExternalFolder(ExternalFolderNodeKind.DepartmentSharedRoot, dept.Id))!.ExternalFolderId.Should().Be("shared-root-id");
    }

    [Fact]
    public async Task Provision_TenantWithoutAllocation_Skipped()
    {
        // Tenant created WITHOUT withProvider=true so no QuotaAllocation
        var tenant = _f.SeedTenant("ACME", withProvider: false);
        var admin = _f.SeedUser(tenant, null, _f.TenantAdminRole);

        var outcome = await _f.CreateService().ProvisionAsync(admin.Id, CancellationToken.None);

        outcome.Should().Be(FolderProvisioningOutcome.Skipped);
        _f.StorageFactory.Verify(f => f.CreateService(It.IsAny<StorageProvider>()), Times.Never);
    }
}
