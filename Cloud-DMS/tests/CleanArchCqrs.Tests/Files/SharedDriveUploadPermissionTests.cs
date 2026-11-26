using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Security;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Files;

/// <summary>
/// Spec 2026-10-28 mục 6.6: Employee không thấy Kho chung phòng; DepartmentAdmin toàn quyền với Kho chung phòng mình.
/// </summary>
public class SharedDriveUploadPermissionTests
{
    private const string DeniedMessage = "Bạn không có quyền truy cập Drive này.";

    private readonly Mock<ICurrentUserService> _currentUser = new();
    private readonly Mock<IStorageServiceFactory> _storageFactory = new();
    private readonly Mock<IVirusScannerService> _virusScanner = new();
    private readonly Mock<FileUploadSecurityTests.IIntentTestStorage> _storage = new();
    private readonly Mock<IAuthorizationMutationCoordinator> _coordinator = new();

    public SharedDriveUploadPermissionTests()
    {
        _virusScanner.Setup(x => x.ScanStreamAsync(It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(VirusScanResult.Clean());
        _storage.Setup(x => x.UploadForIntentAsync(It.IsAny<Stream>(), It.IsAny<Guid>(), It.IsAny<string>(),
                It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("uploaded-key");
        _storageFactory.Setup(x => x.CreateService(It.IsAny<StorageProvider>())).Returns(_storage.Object);
    }

    private sealed record Seed(Tenant Tenant, Department Dept, Department OtherDept,
        User Employee, User DeptAdmin, User OtherDeptAdmin, Folder SharedFolder);

    private static Seed SeedData(AppDbContext db)
    {
        var tenant = new Tenant { Id = Guid.NewGuid(), Name = "Acme Corp", Code = "ACME" };
        var provider = new StorageProvider
        {
            Id = Guid.NewGuid(), Name = "Google Drive", Type = StorageProviderType.GoogleDrive,
            TotalCapacityBytes = 1_000_000, RootFolderId = "root", IsActive = true
        };
        // SharedQuotaBytes là số tổng của Kho chung, phải khớp GrantedBytes của allocation DepartmentShared bên dưới
        var dept = new Department { Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "IT", Code = "IT", StorageQuotaBytes = 50_000, SharedQuotaBytes = 10_000, IsActive = true };
        var otherDept = new Department { Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "Sales", Code = "SALES", StorageQuotaBytes = 50_000, IsActive = true };

        var employeeRole = new Role { Id = Guid.NewGuid(), Name = "Employee" };
        var deptAdminRole = new Role { Id = Guid.NewGuid(), Name = "DepartmentAdmin" };

        var employee = new User(tenant.Id, dept.Id, "emp@acme.com", "Nhan", "Vien", null);
        var deptAdmin = new User(tenant.Id, dept.Id, "lead@acme.com", "Truong", "Phong", null);
        var otherDeptAdmin = new User(tenant.Id, otherDept.Id, "lead-sales@acme.com", "Truong", "Sales", null);

        db.StorageProviders.Add(provider);
        db.Tenants.Add(tenant);
        db.Departments.AddRange(dept, otherDept);
        db.Roles.AddRange(employeeRole, deptAdminRole);
        db.Users.AddRange(employee, deptAdmin, otherDeptAdmin);
        db.UserRoles.AddRange(
            new UserRole { Id = Guid.NewGuid(), UserId = employee.Id, RoleId = employeeRole.Id },
            new UserRole { Id = Guid.NewGuid(), UserId = deptAdmin.Id, RoleId = deptAdminRole.Id },
            new UserRole { Id = Guid.NewGuid(), UserId = otherDeptAdmin.Id, RoleId = deptAdminRole.Id });

        // Quota của Kho chung phòng IT và quota cá nhân của nhân viên — để mọi lần bị từ chối là do quyền, không do quota
        var sharedAllocId = Guid.NewGuid();
        var empAllocId = Guid.NewGuid();
        db.QuotaAllocations.AddRange(
            new QuotaAllocation
            {
                Id = sharedAllocId, TenantId = tenant.Id, OwnerKind = QuotaOwnerKind.DepartmentShared, OwnerId = dept.Id,
                StorageProviderId = provider.Id, RootAllocationId = sharedAllocId, GrantedBytes = 10_000
            },
            new QuotaAllocation
            {
                Id = empAllocId, TenantId = tenant.Id, OwnerKind = QuotaOwnerKind.User, OwnerId = employee.Id,
                StorageProviderId = provider.Id, RootAllocationId = empAllocId, GrantedBytes = 10_000
            });

        // Folder trong Kho chung (ví dụ folder bàn giao khi có người nghỉ việc)
        var sharedFolder = new Folder
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, OwnerId = deptAdmin.Id,
            DriveKind = DriveKind.DepartmentShared, DriveOwnerId = dept.Id, Name = "[Bàn giao] Nguyen Van A"
        };
        db.Folders.Add(sharedFolder);

        db.ExternalFolders.AddRange(
            new ExternalFolder
            {
                Id = Guid.NewGuid(), TenantId = tenant.Id, StorageProviderId = provider.Id,
                NodeKind = ExternalFolderNodeKind.DepartmentSharedRoot, NodeId = dept.Id, ExternalFolderId = "gdrive-it-shared"
            },
            new ExternalFolder
            {
                Id = Guid.NewGuid(), TenantId = tenant.Id, StorageProviderId = provider.Id,
                NodeKind = ExternalFolderNodeKind.Folder, NodeId = sharedFolder.Id, ExternalFolderId = "gdrive-handover"
            });

        db.SaveChanges();
        return new Seed(tenant, dept, otherDept, employee, deptAdmin, otherDeptAdmin, sharedFolder);
    }

    private UploadFileCommandHandler HandlerFor(AppDbContext db, User caller)
    {
        _currentUser.Setup(x => x.UserId).Returns(caller.Id);
        _currentUser.Setup(x => x.TenantId).Returns(caller.TenantId);
        // Giống coordinator thật: chạy persist rồi lưu
        _coordinator.Setup(c => c.ExecuteAsync(It.IsAny<MutationRequest>(), It.IsAny<Guid>(),
                It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .Returns(async (MutationRequest _, Guid _, Func<CancellationToken, Task> persist, CancellationToken ct) =>
            {
                await persist(ct);
                await db.SaveChangesAsync(ct);
                return new MutationReceipt(Guid.NewGuid(), 1, AuthorizationOperationStatus.Applied);
            });
        var security = new FileReadFixture(db, _currentUser);
        return new UploadFileCommandHandler(
            db, _storageFactory.Object, _virusScanner.Object, _currentUser.Object,
            Mock.Of<ILogger<UploadFileCommandHandler>>(),
            new UploadAuthorization(db, security.Resolver, security.Snapshots, new FileAclQuery(db, new Moq.Mock<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>().Object),
                security.Access, new AccessPolicyEvaluator(), new DriveAccessService(_currentUser.Object, db, new Moq.Mock<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>().Object)),
            new UploadQuota(db), _coordinator.Object,
            new DriveAccessService(_currentUser.Object, db, new Moq.Mock<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>().Object),
            new QuotaPlacementService(db), new ExternalFolderService(db),
            Mock.Of<IHandoverLockGuard>());
    }

    private static UploadFileCommand Upload(DriveKind drive, Guid? departmentId, Guid? folderId, MemoryStream stream) => new()
    {
        FileName = "tai-lieu.pdf", ContentType = "application/pdf", FileSize = stream.Length,
        FileStream = stream, Drive = drive, DepartmentId = departmentId, FolderId = folderId
    };

    private static Task<int> SharedFileCount(AppDbContext db, Guid deptId) =>
        db.FileEntries.IgnoreQueryFilters().CountAsync(f => f.DriveKind == DriveKind.DepartmentShared && f.DriveOwnerId == deptId);

    [Fact]
    public async Task Employee_UploadToDepartmentSharedRoot_IsDenied()
    {
        using var db = TestDbContextFactory.Create();
        var s = SeedData(db);
        using var stream = new MemoryStream(new byte[10]);

        var result = await HandlerFor(db, s.Employee)
            .Handle(Upload(DriveKind.DepartmentShared, s.Dept.Id, null, stream), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Be(DeniedMessage);
        (await SharedFileCount(db, s.Dept.Id)).Should().Be(0);
        _storage.Verify(x => x.UploadForIntentAsync(It.IsAny<Stream>(), It.IsAny<Guid>(), It.IsAny<string>(),
            It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Employee_UploadIntoFolderInsideDepartmentShared_IsDenied()
    {
        using var db = TestDbContextFactory.Create();
        var s = SeedData(db);
        using var stream = new MemoryStream(new byte[10]);

        var act = () => HandlerFor(db, s.Employee)
            .Handle(Upload(DriveKind.Personal, null, s.SharedFolder.Id, stream), CancellationToken.None);

        await act.Should().ThrowAsync<AuthorizationChangedException>();
        (await SharedFileCount(db, s.Dept.Id)).Should().Be(0);
        _storage.Verify(x => x.UploadForIntentAsync(It.IsAny<Stream>(), It.IsAny<Guid>(), It.IsAny<string>(),
            It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DepartmentAdmin_UploadToOwnDepartmentSharedRoot_Succeeds()
    {
        using var db = TestDbContextFactory.Create();
        var s = SeedData(db);
        using var stream = new MemoryStream(new byte[10]);

        var result = await HandlerFor(db, s.DeptAdmin)
            .Handle(Upload(DriveKind.DepartmentShared, s.Dept.Id, null, stream), CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.Error);
        var file = await db.FileEntries.IgnoreQueryFilters().SingleAsync(f => f.Id == result.Value!.Id);
        file.DriveKind.Should().Be(DriveKind.DepartmentShared);
        file.DriveOwnerId.Should().Be(s.Dept.Id);
        _storage.Verify(x => x.UploadForIntentAsync(It.IsAny<Stream>(), It.IsAny<Guid>(), It.IsAny<string>(),
            "gdrive-it-shared", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task DepartmentAdmin_UploadIntoFolderInsideOwnDepartmentShared_Succeeds()
    {
        using var db = TestDbContextFactory.Create();
        var s = SeedData(db);
        using var stream = new MemoryStream(new byte[10]);

        var result = await HandlerFor(db, s.DeptAdmin)
            .Handle(Upload(DriveKind.Personal, null, s.SharedFolder.Id, stream), CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.Error);
        var file = await db.FileEntries.IgnoreQueryFilters().SingleAsync(f => f.Id == result.Value!.Id);
        file.DriveKind.Should().Be(DriveKind.DepartmentShared);
        file.FolderId.Should().Be(s.SharedFolder.Id);
    }

    [Fact]
    public async Task OtherDepartmentAdmin_UploadToAnotherDepartmentsShared_IsDenied()
    {
        using var db = TestDbContextFactory.Create();
        var s = SeedData(db);
        using var stream = new MemoryStream(new byte[10]);

        var result = await HandlerFor(db, s.OtherDeptAdmin)
            .Handle(Upload(DriveKind.DepartmentShared, s.Dept.Id, null, stream), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Be(DeniedMessage);
        (await SharedFileCount(db, s.Dept.Id)).Should().Be(0);
    }
}
