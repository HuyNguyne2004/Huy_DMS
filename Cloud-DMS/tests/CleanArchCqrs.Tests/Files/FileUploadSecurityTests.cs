using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Authorization;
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

public class FileUploadSecurityTests
{
    private readonly Mock<ICurrentUserService> _currentUserServiceMock = new();
    private readonly Mock<IStorageServiceFactory> _storageFactoryMock = new();
    private readonly Mock<IVirusScannerService> _virusScannerMock = new();
    private readonly Mock<ILogger<UploadFileCommandHandler>> _loggerMock = new();

    public FileUploadSecurityTests()
    {
        _virusScannerMock.Setup(x => x.ScanStreamAsync(It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(VirusScanResult.Clean());
    }

    private UploadFileCommandHandler BuildHandler(
        AppDbContext context,
        FileReadFixture security,
        IAuthorizationMutationCoordinator coordinator)
    {
        return new UploadFileCommandHandler(
            context,
            _storageFactoryMock.Object,
            _virusScannerMock.Object,
            _currentUserServiceMock.Object,
            _loggerMock.Object,
            new UploadAuthorization(context, security.Resolver, security.Snapshots,
                new FileAclQuery(context, new Moq.Mock<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>().Object), security.Access, new AccessPolicyEvaluator(),
                new DriveAccessService(_currentUserServiceMock.Object, context, new Moq.Mock<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>().Object)),
            new UploadQuota(context),
            coordinator,
            new DriveAccessService(_currentUserServiceMock.Object, context, new Moq.Mock<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>().Object),
            new QuotaPlacementService(context),
            new ExternalFolderService(context),
            new Mock<IHandoverLockGuard>().Object);
    }

    [Fact]
    public async Task Handle_WhenCallerIsSystemAdmin_ShouldRejectImmediately()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var sysAdminUser = new User(null, null, "admin@clouddms.com", "System", "Admin", null);
        var sysAdminRole = new Role { Id = Guid.NewGuid(), Name = "SystemAdmin" };
        context.Users.Add(sysAdminUser);
        context.Roles.Add(sysAdminRole);
        context.UserRoles.Add(new UserRole { Id = Guid.NewGuid(), UserId = sysAdminUser.Id, RoleId = sysAdminRole.Id });
        await context.SaveChangesAsync();

        _currentUserServiceMock.Setup(x => x.UserId).Returns(sysAdminUser.Id);
        _currentUserServiceMock.Setup(x => x.Role).Returns("SystemAdmin");

        var security = new FileReadFixture(context, _currentUserServiceMock);
        var handler = BuildHandler(context, security, new Mock<IAuthorizationMutationCoordinator>(MockBehavior.Strict).Object);

        using var stream = new MemoryStream(new byte[] { 1, 2, 3 });
        var command = new UploadFileCommand
        {
            FileName = "test.pdf",
            ContentType = "application/pdf",
            FileSize = 3,
            FileStream = stream
        };

        // Act & Assert: SystemAdmin has no tenant context â†’ FileAccessContextResolver throws UnauthorizedAccessException
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => handler.Handle(command, CancellationToken.None));
    }

    [Fact]
    public async Task Handle_WhenUserHasNoQuota_ShouldRejectImmediately()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var tenant = new Tenant { Id = Guid.NewGuid(), Name = "Acme Corp", Code = "ACME" };
        var provider = new StorageProvider { Id = Guid.NewGuid(), Name = "Local", Type = StorageProviderType.Local, TotalCapacityBytes = 1000000 };
        // tenant.StorageProviderId removed
        // tenant.StorageProvider removed

        var department = new Department { Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "IT", Code = "IT", StorageQuotaBytes = 50000, IsActive = true };
        var employee = new User(tenant.Id, department.Id, "emp@acme.com", "John", "Doe", null);
        var employeeRole = new Role { Id = Guid.NewGuid(), Name = "Employee" };

        context.StorageProviders.Add(provider);
        context.Tenants.Add(tenant);
        context.Departments.Add(department);
        context.Users.Add(employee);
        context.Roles.Add(employeeRole);
        context.UserRoles.Add(new UserRole { Id = Guid.NewGuid(), UserId = employee.Id, RoleId = employeeRole.Id });
        await context.SaveChangesAsync();

        _currentUserServiceMock.Setup(x => x.UserId).Returns(employee.Id);
        _currentUserServiceMock.Setup(x => x.TenantId).Returns(tenant.Id);
        _currentUserServiceMock.Setup(x => x.Role).Returns("Employee");

        var security = new FileReadFixture(context, _currentUserServiceMock);
        var handler = BuildHandler(context, security, new Mock<IAuthorizationMutationCoordinator>(MockBehavior.Strict).Object);

        using var stream = new MemoryStream(new byte[] { 1, 2, 3 });
        var command = new UploadFileCommand
        {
            FileName = "document.pdf",
            ContentType = "application/pdf",
            FileSize = 3,
            FileStream = stream
        };

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert: no quota allocation â†’ PickAsync rejects
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("Không còn phần dung lượng nào đủ chỗ cho tệp này");
    }

    [Fact]
    public async Task Handle_WhenFileSizeExceedsUserQuota_ShouldRejectWithQuotaExceededMessage()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var tenant = new Tenant { Id = Guid.NewGuid(), Name = "Acme Corp", Code = "ACME" };
        var provider = new StorageProvider { Id = Guid.NewGuid(), Name = "Local", Type = StorageProviderType.Local, TotalCapacityBytes = 1000000 };
        // tenant.StorageProviderId removed
        // tenant.StorageProvider removed

        var department = new Department { Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "IT", Code = "IT", StorageQuotaBytes = 50000, IsActive = true };
        var employee = new User(tenant.Id, department.Id, "emp@acme.com", "John", "Doe", null);
        var employeeRole = new Role { Id = Guid.NewGuid(), Name = "Employee" };

        // Quota already at limit: UsedBytes >= QuotaBytes â†’ IsUploadLocked returns true
        var userQuota = new UserStorageQuota { Id = Guid.NewGuid(), UserId = employee.Id, QuotaBytes = 100, UsedBytes = 100 };

        context.StorageProviders.Add(provider);
        context.Tenants.Add(tenant);
        context.Departments.Add(department);
        context.Users.Add(employee);
        context.Roles.Add(employeeRole);
        context.UserRoles.Add(new UserRole { Id = Guid.NewGuid(), UserId = employee.Id, RoleId = employeeRole.Id });
        context.UserStorageQuotas.Add(userQuota);
        await context.SaveChangesAsync();

        _currentUserServiceMock.Setup(x => x.UserId).Returns(employee.Id);
        _currentUserServiceMock.Setup(x => x.TenantId).Returns(tenant.Id);
        _currentUserServiceMock.Setup(x => x.Role).Returns("Employee");

        var security = new FileReadFixture(context, _currentUserServiceMock);
        var handler = BuildHandler(context, security, new Mock<IAuthorizationMutationCoordinator>(MockBehavior.Strict).Object);

        using var stream = new MemoryStream(new byte[20]);
        var command = new UploadFileCommand
        {
            FileName = "large.pdf",
            ContentType = "application/pdf",
            FileSize = 20,
            FileStream = stream
        };

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert: IsUploadLocked (UsedBytes >= QuotaBytes) â†’ PickAsync throws locked error
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("Đã vượt hạn mức lưu trữ");
    }

    public interface IIntentTestStorage : IStorageService, IIntentObjectStorage {}

    [Fact]
    public async Task Handle_WithExplicitFolderId_RoutesToExternalFolderIdOnProvider()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var tenant = new Tenant { Id = Guid.NewGuid(), Name = "Acme Corp", Code = "ACME" };
        var provider = new StorageProvider { Id = Guid.NewGuid(), Name = "Google Drive", Type = StorageProviderType.GoogleDrive, TotalCapacityBytes = 1000000, RootFolderId = "root-drive-id", IsActive = true };
        // tenant.StorageProviderId removed
        // tenant.StorageProvider removed

        var department = new Department { Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "IT", Code = "IT", StorageQuotaBytes = 50000, IsActive = true };
        var employee = new User(tenant.Id, department.Id, "emp@acme.com", "John", "Doe", null);
        var employeeRole = new Role { Id = Guid.NewGuid(), Name = "Employee" };

        var targetFolder = new Folder
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = department.Id,
            Name = "Project Alpha",
            DriveKind = DriveKind.Personal,
            DriveOwnerId = employee.Id
        };

        // QuotaAllocation: leaf allocation for employee on provider
        var allocationId = Guid.NewGuid();
        var allocation = new QuotaAllocation
        {
            Id = allocationId,
            TenantId = tenant.Id,
            OwnerKind = QuotaOwnerKind.User,
            OwnerId = employee.Id,
            StorageProviderId = provider.Id,
            RootAllocationId = allocationId,
            GrantedBytes = 10000,
            UsedBytes = 0
        };

        // Pre-seed ExternalFolder so EnsureFolderAsync returns immediately
        var externalFolder = new ExternalFolder
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            StorageProviderId = provider.Id,
            NodeKind = ExternalFolderNodeKind.Folder,
            NodeId = targetFolder.Id,
            ExternalFolderId = "gdrive-folder-alpha-123"
        };

        context.StorageProviders.Add(provider);
        context.Tenants.Add(tenant);
        context.Departments.Add(department);
        context.Users.Add(employee);
        context.Roles.Add(employeeRole);
        context.UserRoles.Add(new UserRole { Id = Guid.NewGuid(), UserId = employee.Id, RoleId = employeeRole.Id });
        context.Folders.Add(targetFolder);
        context.QuotaAllocations.Add(allocation);
        context.ExternalFolders.Add(externalFolder);
        await context.SaveChangesAsync();

        _currentUserServiceMock.Setup(x => x.UserId).Returns(employee.Id);
        _currentUserServiceMock.Setup(x => x.TenantId).Returns(tenant.Id);
        _currentUserServiceMock.Setup(x => x.Role).Returns("Employee");

        var storageMock = new Mock<IIntentTestStorage>();
        string? capturedParentFolderId = null;
        storageMock.Setup(x => x.UploadForIntentAsync(It.IsAny<Stream>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback<Stream, Guid, string, string?, CancellationToken>((stream, intentId, contentType, parentFolderId, ct) =>
            {
                capturedParentFolderId = parentFolderId;
            })
            .ReturnsAsync("uploaded-storage-key-1");

        _storageFactoryMock.Setup(x => x.CreateService(It.IsAny<StorageProvider>()))
            .Returns(storageMock.Object);

        var coordinatorMock = new Mock<IAuthorizationMutationCoordinator>();
        coordinatorMock.Setup(c => c.ExecuteAsync(It.IsAny<MutationRequest>(), It.IsAny<Guid>(), It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .Returns(async (MutationRequest req, Guid actor, Func<CancellationToken, Task> persist, CancellationToken ct) =>
            {
                await persist(ct);
                return new MutationReceipt(Guid.NewGuid(), 1, AuthorizationOperationStatus.Applied);
            });

        var security = new FileReadFixture(context, _currentUserServiceMock);
        var handler = BuildHandler(context, security, coordinatorMock.Object);

        using var stream = new MemoryStream(new byte[10]);
        var command = new UploadFileCommand
        {
            FileName = "spec.pdf",
            ContentType = "application/pdf",
            FileSize = 10,
            FileStream = stream,
            FolderId = targetFolder.Id
        };

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value!.FolderId.Should().Be(targetFolder.Id);
        // Routes to the physical folder ID on Google Drive, not the database GUID
        capturedParentFolderId.Should().Be("gdrive-folder-alpha-123");
        capturedParentFolderId.Should().NotBe(targetFolder.Id.ToString());
    }

    [Fact]
    public async Task Handle_WithoutFolderId_RoutesToUserRootFolderOnProvider()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var tenant = new Tenant { Id = Guid.NewGuid(), Name = "Acme Corp", Code = "ACME" };
        var provider = new StorageProvider { Id = Guid.NewGuid(), Name = "Google Drive", Type = StorageProviderType.GoogleDrive, TotalCapacityBytes = 1000000, RootFolderId = "root-drive-id", IsActive = true };
        // tenant.StorageProviderId removed
        // tenant.StorageProvider removed

        var department = new Department { Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "IT", Code = "IT", StorageQuotaBytes = 50000, IsActive = true };
        var employee = new User(tenant.Id, department.Id, "emp@acme.com", "John", "Doe", null);
        var employeeRole = new Role { Id = Guid.NewGuid(), Name = "Employee" };

        var allocationId = Guid.NewGuid();
        var allocation = new QuotaAllocation
        {
            Id = allocationId,
            TenantId = tenant.Id,
            OwnerKind = QuotaOwnerKind.User,
            OwnerId = employee.Id,
            StorageProviderId = provider.Id,
            RootAllocationId = allocationId,
            GrantedBytes = 10000,
            UsedBytes = 0
        };

        // Pre-seed ExternalFolder for the user root (DriveRoot(Personal, employee.Id) = UserRoot)
        var externalUserRoot = new ExternalFolder
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            StorageProviderId = provider.Id,
            NodeKind = ExternalFolderNodeKind.UserRoot,
            NodeId = employee.Id,
            ExternalFolderId = "gdrive-personal-folder-456"
        };

        context.StorageProviders.Add(provider);
        context.Tenants.Add(tenant);
        context.Departments.Add(department);
        context.Users.Add(employee);
        context.Roles.Add(employeeRole);
        context.UserRoles.Add(new UserRole { Id = Guid.NewGuid(), UserId = employee.Id, RoleId = employeeRole.Id });
        context.QuotaAllocations.Add(allocation);
        context.ExternalFolders.Add(externalUserRoot);
        await context.SaveChangesAsync();

        _currentUserServiceMock.Setup(x => x.UserId).Returns(employee.Id);
        _currentUserServiceMock.Setup(x => x.TenantId).Returns(tenant.Id);
        _currentUserServiceMock.Setup(x => x.Role).Returns("Employee");

        var storageMock = new Mock<IIntentTestStorage>();
        string? capturedParentFolderId = null;
        storageMock.Setup(x => x.UploadForIntentAsync(It.IsAny<Stream>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback<Stream, Guid, string, string?, CancellationToken>((stream, intentId, contentType, parentFolderId, ct) =>
            {
                capturedParentFolderId = parentFolderId;
            })
            .ReturnsAsync("uploaded-storage-key-2");

        _storageFactoryMock.Setup(x => x.CreateService(It.IsAny<StorageProvider>()))
            .Returns(storageMock.Object);

        var coordinatorMock = new Mock<IAuthorizationMutationCoordinator>();
        coordinatorMock.Setup(c => c.ExecuteAsync(It.IsAny<MutationRequest>(), It.IsAny<Guid>(), It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .Returns(async (MutationRequest req, Guid actor, Func<CancellationToken, Task> persist, CancellationToken ct) =>
            {
                await persist(ct);
                return new MutationReceipt(Guid.NewGuid(), 1, AuthorizationOperationStatus.Applied);
            });

        var security = new FileReadFixture(context, _currentUserServiceMock);
        var handler = BuildHandler(context, security, coordinatorMock.Object);

        using var stream = new MemoryStream(new byte[10]);
        var command = new UploadFileCommand
        {
            FileName = "personal-note.pdf",
            ContentType = "application/pdf",
            FileSize = 10,
            FileStream = stream,
            FolderId = null // No folder â†’ drive root
        };

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        // No FolderId was provided â†’ FileEntry.FolderId is null
        result.Value!.FolderId.Should().BeNull();
        // Routes to the user's root folder on Google Drive via ExternalFolderService
        capturedParentFolderId.Should().Be("gdrive-personal-folder-456");
    }

    [Fact]
    public async Task Handle_WhenNoExternalFolderRow_CreatesPhysicalFolderAndPersistsToExternalFolders()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var tenant = new Tenant { Id = Guid.NewGuid(), Name = "Acme Corp", Code = "ACME" };
        var provider = new StorageProvider { Id = Guid.NewGuid(), Name = "Google Drive", Type = StorageProviderType.GoogleDrive, TotalCapacityBytes = 1000000, RootFolderId = "root-drive-id", IsActive = true };
        // tenant.StorageProviderId removed
        // tenant.StorageProvider removed

        var department = new Department { Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "IT", Code = "IT", StorageQuotaBytes = 50000, IsActive = true };
        var employee = new User(tenant.Id, department.Id, "emp@acme.com", "John", "Doe", null);
        var employeeRole = new Role { Id = Guid.NewGuid(), Name = "Employee" };

        var targetFolder = new Folder
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = department.Id,
            Name = "Unsynced Folder",
            DriveKind = DriveKind.Personal,
            DriveOwnerId = employee.Id,
        };

        var allocationId = Guid.NewGuid();
        var allocation = new QuotaAllocation
        {
            Id = allocationId,
            TenantId = tenant.Id,
            OwnerKind = QuotaOwnerKind.User,
            OwnerId = employee.Id,
            StorageProviderId = provider.Id,
            RootAllocationId = allocationId,
            GrantedBytes = 10000,
            UsedBytes = 0
        };

        // Pre-seed ExternalFolder for UserRoot so the hierarchy chain terminates
        var externalUserRoot = new ExternalFolder
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            StorageProviderId = provider.Id,
            NodeKind = ExternalFolderNodeKind.UserRoot,
            NodeId = employee.Id,
            ExternalFolderId = "gdrive-userroot-id"
        };

        context.StorageProviders.Add(provider);
        context.Tenants.Add(tenant);
        context.Departments.Add(department);
        context.Users.Add(employee);
        context.Roles.Add(employeeRole);
        context.UserRoles.Add(new UserRole { Id = Guid.NewGuid(), UserId = employee.Id, RoleId = employeeRole.Id });
        context.Folders.Add(targetFolder);
        context.QuotaAllocations.Add(allocation);
        context.ExternalFolders.Add(externalUserRoot);
        await context.SaveChangesAsync();

        _currentUserServiceMock.Setup(x => x.UserId).Returns(employee.Id);
        _currentUserServiceMock.Setup(x => x.TenantId).Returns(tenant.Id);
        _currentUserServiceMock.Setup(x => x.Role).Returns("Employee");

        var storageMock = new Mock<IIntentTestStorage>();
        string? capturedParentFolderId = null;
        // ExternalFolderService calls CreateFolderAsync(folder.Id.ToString("N"), parentPhysicalId)
        storageMock.Setup(x => x.CreateFolderAsync(targetFolder.Id.ToString("N"), "gdrive-userroot-id", It.IsAny<CancellationToken>()))
            .ReturnsAsync("lazy-created-cloud-folder-789");

        storageMock.Setup(x => x.UploadForIntentAsync(It.IsAny<Stream>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback<Stream, Guid, string, string?, CancellationToken>((stream, intentId, contentType, parentFolderId, ct) =>
            {
                capturedParentFolderId = parentFolderId;
            })
            .ReturnsAsync("uploaded-storage-key-3");

        _storageFactoryMock.Setup(x => x.CreateService(It.IsAny<StorageProvider>()))
            .Returns(storageMock.Object);

        var coordinatorMock = new Mock<IAuthorizationMutationCoordinator>();
        coordinatorMock.Setup(c => c.ExecuteAsync(It.IsAny<MutationRequest>(), It.IsAny<Guid>(), It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .Returns(async (MutationRequest req, Guid actor, Func<CancellationToken, Task> persist, CancellationToken ct) =>
            {
                await persist(ct);
                return new MutationReceipt(Guid.NewGuid(), 1, AuthorizationOperationStatus.Applied);
            });

        var security = new FileReadFixture(context, _currentUserServiceMock);
        var handler = BuildHandler(context, security, coordinatorMock.Object);

        using var stream = new MemoryStream(new byte[10]);
        var command = new UploadFileCommand
        {
            FileName = "document.pdf",
            ContentType = "application/pdf",
            FileSize = 10,
            FileStream = stream,
            FolderId = targetFolder.Id
        };

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        // ExternalFolderService called CreateFolderAsync to create the physical folder
        storageMock.Verify(x => x.CreateFolderAsync(targetFolder.Id.ToString("N"), "gdrive-userroot-id", It.IsAny<CancellationToken>()), Times.Once);
        // File was uploaded into the newly created physical folder
        capturedParentFolderId.Should().Be("lazy-created-cloud-folder-789");
        // ExternalFolders table was updated with the new physical folder ID
        var extFolder = await context.ExternalFolders.FindAsync(
            (await context.ExternalFolders.FirstAsync(ef =>
                ef.NodeKind == ExternalFolderNodeKind.Folder && ef.NodeId == targetFolder.Id)).Id);
        extFolder!.ExternalFolderId.Should().Be("lazy-created-cloud-folder-789");
    }
}

