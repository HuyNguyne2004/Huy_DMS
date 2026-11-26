using CleanArchCqrs.Application.Common.Authorization;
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
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Files;

/// <summary>
/// Tests 3-10 from Task-7 reviewer findings.
/// </summary>
public class UploadFlowTests
{
    [Fact]
    public async Task ArchiveRejectsProviderWithoutByteRangeCapability()
    {
        using var context = TestDbContextFactory.Create();
        var (provider, tenant, _, employee, _, _) = BuildStandardSetup(context);
        provider.Type = StorageProviderType.OneDrive;
        await context.SaveChangesAsync();
        _currentUserMock.Setup(x => x.UserId).Returns(employee.Id);
        _currentUserMock.Setup(x => x.TenantId).Returns(tenant.Id);
        var security = new FileReadFixture(context, _currentUserMock);
        _storageFactoryMock.Setup(x => x.CreateService(It.IsAny<StorageProvider>())).Returns(Mock.Of<IStorageService>());
        using var stream = new MemoryStream(new byte[20]);
        var result = await BuildHandler(context, security).Handle(new UploadFileCommand
        {
            FileName = "package.zip", ContentType = "application/zip", FileSize = 20,
            FileStream = stream, ArchiveManifest = []
        }, default);
        Assert.False(result.IsSuccess);
        Assert.Contains("ZIP byte ranges", result.Error);

        Assert.Empty(context.LegacyUploadIntents);
    }

    private readonly Mock<ICurrentUserService> _currentUserMock = new();
    private readonly Mock<IStorageServiceFactory> _storageFactoryMock = new();
    private readonly Mock<IVirusScannerService> _virusScannerMock = new();
    private readonly Mock<ILogger<UploadFileCommandHandler>> _loggerMock = new();

    public UploadFlowTests()
    {
        _virusScannerMock.Setup(x => x.ScanStreamAsync(It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(VirusScanResult.Clean());
    }

    private UploadFileCommandHandler BuildHandler(AppDbContext context, FileReadFixture security)
    {
        var coordinator = new Mock<IAuthorizationMutationCoordinator>();
        coordinator.Setup(c => c.ExecuteAsync(It.IsAny<MutationRequest>(), It.IsAny<Guid>(),
                It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .Returns<MutationRequest, Guid, Func<CancellationToken, Task>, CancellationToken>(
                async (req, uid, work, ct) =>
                {
                    await work(ct);
                    return new MutationReceipt(Guid.NewGuid(), 1, AuthorizationOperationStatus.Applied);
                });
        return new UploadFileCommandHandler(
            context, _storageFactoryMock.Object, _virusScannerMock.Object,
            _currentUserMock.Object, _loggerMock.Object,
            new UploadAuthorization(context, security.Resolver, security.Snapshots,
                new FileAclQuery(context, new Moq.Mock<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>().Object), security.Access, new AccessPolicyEvaluator(),
                new DriveAccessService(_currentUserMock.Object, context, new Moq.Mock<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>().Object)),
            new UploadQuota(context),
            coordinator.Object,
            new DriveAccessService(_currentUserMock.Object, context, new Moq.Mock<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>().Object),
            new QuotaPlacementService(context),
            new ExternalFolderService(context),
            new Mock<IHandoverLockGuard>().Object);
    }

    private static (StorageProvider provider, Tenant tenant, Department dept, User employee, Role employeeRole,
        QuotaAllocation alloc)
        BuildStandardSetup(AppDbContext context, long allocGranted = 100_000)
    {
        var provider = new StorageProvider
        {
            Id = Guid.NewGuid(), Name = "Local", Type = StorageProviderType.Local,
            TotalCapacityBytes = 1_000_000, IsActive = true
        };
        var tenant = new Tenant
        {
            Id = Guid.NewGuid(), Name = "Acme", Code = "ACME",
            StorageQuotaBytes = 1_000_000
        };
        var dept = new Department
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "IT", Code = "IT",
            QuotaBytes = 500_000, IsActive = true
        };
        var employee = new User(tenant.Id, dept.Id, $"emp_{Guid.NewGuid():N}@acme.com", "John", "Doe", null);
        var employeeRole = new Role { Id = Guid.NewGuid(), Name = "Employee" };
        var allocId = Guid.NewGuid();
        var alloc = new QuotaAllocation
        {
            Id = allocId, TenantId = tenant.Id, OwnerKind = QuotaOwnerKind.User,
            OwnerId = employee.Id, StorageProviderId = provider.Id,
            RootAllocationId = allocId, GrantedBytes = allocGranted, UsedBytes = 0
        };
        var userQuota = new UserStorageQuota
        {
            Id = Guid.NewGuid(), UserId = employee.Id, QuotaBytes = allocGranted, UsedBytes = 0
        };
        context.StorageProviders.Add(provider);
        context.Tenants.Add(tenant);
        context.Departments.Add(dept);
        context.Users.Add(employee);
        context.Roles.Add(employeeRole);
        context.UserRoles.Add(new UserRole { Id = Guid.NewGuid(), UserId = employee.Id, RoleId = employeeRole.Id });
        context.QuotaAllocations.Add(alloc);
        context.UserStorageQuotas.Add(userQuota);
        return (provider, tenant, dept, employee, employeeRole, alloc);
    }

    // â”€â”€ Test 3 â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

    [Fact]
    public async Task Upload_ByTenantAdmin_Rejected()
    {
        using var context = TestDbContextFactory.Create();
        var (provider, tenant, dept, _, _, _) = BuildStandardSetup(context);

        var tenantAdminUser = new User(tenant.Id, null, $"tadmin_{Guid.NewGuid():N}@acme.com", "Admin", "User", null);
        var tenantAdminRole = new Role { Id = Guid.NewGuid(), Name = "TenantAdmin" };
        context.Users.Add(tenantAdminUser);
        context.Roles.Add(tenantAdminRole);
        context.UserRoles.Add(new UserRole
            { Id = Guid.NewGuid(), UserId = tenantAdminUser.Id, RoleId = tenantAdminRole.Id });
        await context.SaveChangesAsync();

        _currentUserMock.Setup(x => x.UserId).Returns(tenantAdminUser.Id);
        _currentUserMock.Setup(x => x.TenantId).Returns(tenant.Id);
        _currentUserMock.Setup(x => x.Role).Returns("TenantAdmin");

        var security = new FileReadFixture(context, _currentUserMock);
        var handler = BuildHandler(context, security);

        using var stream = new MemoryStream(new byte[10]);
        var command = new UploadFileCommand
        {
            FileName = "report.pdf", ContentType = "application/pdf",
            FileSize = 10, FileStream = stream, Drive = DriveKind.Personal
        };

        var result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().NotBeNullOrEmpty();
    }

    // â”€â”€ Test 4 â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

    [Fact]
    public async Task Upload_ToSharedDrive_ByEmployee_Denied()
    {
        // An Employee trying to upload to DepartmentShared drive is denied.
        using var context = TestDbContextFactory.Create();
        var (provider, tenant, dept, employee, _, _) = BuildStandardSetup(context);
        await context.SaveChangesAsync();

        _currentUserMock.Setup(x => x.UserId).Returns(employee.Id);
        _currentUserMock.Setup(x => x.TenantId).Returns(tenant.Id);
        _currentUserMock.Setup(x => x.Role).Returns("Employee");
        _currentUserMock.Setup(x => x.DepartmentId).Returns(dept.Id);

        var security = new FileReadFixture(context, _currentUserMock);
        var handler = BuildHandler(context, security);

        using var stream = new MemoryStream(new byte[10]);
        var command = new UploadFileCommand
        {
            FileName = "shared.pdf", ContentType = "application/pdf",
            FileSize = 10, FileStream = stream,
            Drive = DriveKind.DepartmentShared, DepartmentId = dept.Id
        };

        var result = await handler.Handle(command, CancellationToken.None);

        // Employee cannot upload to DepartmentShared â†’ DriveAccessDeniedException â†’ failure
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().NotBeNullOrEmpty();
    }

    // â”€â”€ Test 5 â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

    [Fact]
    public async Task Upload_RecordsAllocationDriveAndProvider()
    {
        // After a successful upload, FileEntry.QuotaAllocationId, DriveKind, DriveOwnerId, StorageProviderId are set.
        using var context = TestDbContextFactory.Create();
        var (provider, tenant, dept, employee, _, alloc) = BuildStandardSetup(context);
        await context.SaveChangesAsync();

        // Pre-seed ExternalFolder so EnsureFolderAsync returns immediately
        context.ExternalFolders.Add(new ExternalFolder
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, StorageProviderId = provider.Id,
            NodeKind = ExternalFolderNodeKind.UserRoot, NodeId = employee.Id,
            ExternalFolderId = "user-root-ext-id"
        });
        await context.SaveChangesAsync();

        _currentUserMock.Setup(x => x.UserId).Returns(employee.Id);
        _currentUserMock.Setup(x => x.TenantId).Returns(tenant.Id);
        _currentUserMock.Setup(x => x.Role).Returns("Employee");
        _currentUserMock.Setup(x => x.DepartmentId).Returns(dept.Id);

        var storageMock = new Mock<IStorageService>();
        _storageFactoryMock.Setup(x => x.CreateService(It.IsAny<StorageProvider>()))
            .Returns(storageMock.As<IIntentObjectStorage>().As<IStorageService>().Object);
        storageMock.As<IIntentObjectStorage>()
            .Setup(x => x.UploadForIntentAsync(It.IsAny<Stream>(), It.IsAny<Guid>(),
                It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("storage-key-test");

        var security = new FileReadFixture(context, _currentUserMock);
        var handler = BuildHandler(context, security);

        using var stream = new MemoryStream(new byte[20]);
        var command = new UploadFileCommand
        {
            FileName = "document.pdf", ContentType = "application/pdf",
            FileSize = 20, FileStream = stream, Drive = DriveKind.Personal
        };

        var result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var fileEntry = await context.FileEntries.FindAsync(result.Value!.Id);
        fileEntry.Should().NotBeNull();
        fileEntry!.QuotaAllocationId.Should().Be(alloc.Id);
        fileEntry.DriveKind.Should().Be(DriveKind.Personal);
        fileEntry.DriveOwnerId.Should().Be(employee.Id);
        fileEntry.StorageProviderId.Should().Be(provider.Id);
    }

    // â”€â”€ Test 6 â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

    [Fact]
    public async Task Upload_CreatesPhysicalPathOnChosenProvider()
    {
        // EnsureFolderAsync is called with the StorageNode and provider; storage receives parentFolderId.
        using var context = TestDbContextFactory.Create();
        var (provider, tenant, dept, employee, _, alloc) = BuildStandardSetup(context);

        // Pre-seed ExternalFolder for the drive root so EnsureFolderAsync returns "root-id"
        var externalFolder = new ExternalFolder
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, StorageProviderId = provider.Id,
            NodeKind = ExternalFolderNodeKind.UserRoot,
            NodeId = employee.Id,
            ExternalFolderId = "root-folder-id"
        };
        context.ExternalFolders.Add(externalFolder);
        await context.SaveChangesAsync();

        _currentUserMock.Setup(x => x.UserId).Returns(employee.Id);
        _currentUserMock.Setup(x => x.TenantId).Returns(tenant.Id);
        _currentUserMock.Setup(x => x.Role).Returns("Employee");
        _currentUserMock.Setup(x => x.DepartmentId).Returns(dept.Id);

        string? capturedParentFolderId = null;
        var storageMock = new Mock<IStorageService>();
        _storageFactoryMock.Setup(x => x.CreateService(It.IsAny<StorageProvider>()))
            .Returns(storageMock.As<IIntentObjectStorage>().As<IStorageService>().Object);
        storageMock.As<IIntentObjectStorage>()
            .Setup(x => x.UploadForIntentAsync(It.IsAny<Stream>(), It.IsAny<Guid>(),
                It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback<Stream, Guid, string, string?, CancellationToken>(
                (_, _, _, parentId, _) => capturedParentFolderId = parentId)
            .ReturnsAsync("storage-key-test");

        var security = new FileReadFixture(context, _currentUserMock);
        var handler = BuildHandler(context, security);

        using var stream = new MemoryStream(new byte[20]);
        var command = new UploadFileCommand
        {
            FileName = "document.pdf", ContentType = "application/pdf",
            FileSize = 20, FileStream = stream, Drive = DriveKind.Personal
        };

        var result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        capturedParentFolderId.Should().Be("root-folder-id");
    }

    // â”€â”€ Test 7 â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

    public interface IMultipartStorage : IMultipartObjectStorage, IStorageService { }

    [Fact]
    public async Task BeginSession_PassesPhysicalParentFolderToMultipartStorage()
    {
        // IMultipartObjectStorage.BeginAsync must receive the parentFolderId resolved
        // by EnsureFolderAsync so the upload lands in the correct cloud folder.
        using var context = TestDbContextFactory.Create();

        var provider = new StorageProvider
        {
            Id = Guid.NewGuid(), Name = "Google Drive", Type = StorageProviderType.GoogleDrive,
            TotalCapacityBytes = 1_000_000_000, IsActive = true, RootFolderId = "root"
        };
        var tenant = new Tenant
        {
            Id = Guid.NewGuid(), Name = "Acme", Code = "ACME4",
            StorageQuotaBytes = 1_000_000_000
        };
        var dept = new Department
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "IT", Code = "IT4",
            QuotaBytes = 500_000_000, IsActive = true
        };
        var employee = new User(tenant.Id, dept.Id, $"emp_{Guid.NewGuid():N}@acme.com", "Jane", "Smith", null);
        var role = new Role { Id = Guid.NewGuid(), Name = "Employee" };
        var userQuota = new UserStorageQuota
            { Id = Guid.NewGuid(), UserId = employee.Id, QuotaBytes = 100_000_000, UsedBytes = 0 };

        var targetFolder = new Folder
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id,
            Name = "Reports", DriveKind = DriveKind.Personal, DriveOwnerId = employee.Id
        };

        var allocId = Guid.NewGuid();
        var alloc = new QuotaAllocation
        {
            Id = allocId, TenantId = tenant.Id, OwnerKind = QuotaOwnerKind.User,
            OwnerId = employee.Id, StorageProviderId = provider.Id,
            RootAllocationId = allocId, GrantedBytes = 100_000_000, UsedBytes = 0
        };

        // Pre-seed ExternalFolder so EnsureFolderAsync returns "physical-folder-123"
        var externalFolder = new ExternalFolder
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, StorageProviderId = provider.Id,
            NodeKind = ExternalFolderNodeKind.Folder, NodeId = targetFolder.Id,
            ExternalFolderId = "physical-folder-123"
        };

        context.StorageProviders.Add(provider);
        context.Tenants.Add(tenant);
        context.Departments.Add(dept);
        context.Users.Add(employee);
        context.Roles.Add(role);
        context.UserRoles.Add(new UserRole { Id = Guid.NewGuid(), UserId = employee.Id, RoleId = role.Id });
        context.QuotaAllocations.Add(alloc);
        context.UserStorageQuotas.Add(userQuota);
        context.Folders.Add(targetFolder);
        context.ExternalFolders.Add(externalFolder);
        await context.SaveChangesAsync();

        _currentUserMock.Setup(x => x.UserId).Returns(employee.Id);
        _currentUserMock.Setup(x => x.TenantId).Returns(tenant.Id);
        _currentUserMock.Setup(x => x.Role).Returns("Employee");
        _currentUserMock.Setup(x => x.DepartmentId).Returns(dept.Id);

        // Mock IMultipartObjectStorage â€” capture parentFolderId passed to BeginAsync
        string? capturedParentFolderId = null;
        var storageMock = new Mock<IMultipartStorage>();
        storageMock.As<IRangeObjectStorage>(); // archiveKind support
        storageMock.Setup(x => x.BeginAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string?>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, string?, long, CancellationToken>(
                (_, _, parentId, _, _) => capturedParentFolderId = parentId)
            .ReturnsAsync("upload-id-xyz");

        _storageFactoryMock.Setup(x => x.CreateService(It.IsAny<StorageProvider>()))
            .Returns(storageMock.Object);

        var security = new FileReadFixture(context, _currentUserMock);
        var driveAccess = new DriveAccessService(_currentUserMock.Object, context, new Moq.Mock<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>().Object);
        var uploadAuth = new UploadAuthorization(context, security.Resolver, security.Snapshots,
            new FileAclQuery(context, new Moq.Mock<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>().Object), security.Access, new AccessPolicyEvaluator(), driveAccess);
        var quota = new UploadQuota(context);
        var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Upload:MaxStorageBytes"] = "1000000000",
                ["Upload:MaxStagingBytesPerProvider"] = "1000000000"
            })
            .Build();

        var multipartService = new Application.Features.Files.Commands.BeginMultipartUpload.MultipartUploadService(
            context, uploadAuth, quota, _storageFactoryMock.Object,
            new Mock<IAuthorizationMutationCoordinator>().Object,
            configuration, driveAccess,
            new QuotaPlacementService(context), new ExternalFolderService(context),
            new Mock<IHandoverLockGuard>().Object);

        var command = new Application.Features.Files.Commands.BeginMultipartUpload.BeginMultipartUploadCommand(
            "report.pdf", 5_000_000, targetFolder.Id, null,
            Guid.NewGuid().ToString("N"), ArchiveKind: "file");

        // Act
        var session = await multipartService.BeginAsync(command, CancellationToken.None);

        // Assert: BeginAsync on the storage received the physical folder ID from EnsureFolderAsync
        capturedParentFolderId.Should().Be("physical-folder-123",
            "EnsureFolderAsync resolved the folder to 'physical-folder-123' and it must be passed to storage.BeginAsync");
        session.Should().NotBeNull();
    }

    // â”€â”€ Test 8 â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

    [Fact]
    public async Task Upload_WhenTenantsOriginalProviderInactive_UsesNextAllocation()
    {
        // Provider A inactive; Provider B active â†’ allocation on B is picked.
        using var context = TestDbContextFactory.Create();

        var providerA = new StorageProvider
        {
            Id = Guid.NewGuid(), Name = "ProviderA", Type = StorageProviderType.Local,
            TotalCapacityBytes = 1_000_000, IsActive = false // INACTIVE
        };
        var providerB = new StorageProvider
        {
            Id = Guid.NewGuid(), Name = "ProviderB", Type = StorageProviderType.Local,
            TotalCapacityBytes = 1_000_000, IsActive = true
        };
        var tenant = new Tenant
        {
            Id = Guid.NewGuid(), Name = "Acme", Code = "ACME2",
            StorageQuotaBytes = 1_000_000
        };
        var dept = new Department
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "IT2", Code = "IT2",
            QuotaBytes = 500_000, IsActive = true
        };
        var employee = new User(tenant.Id, dept.Id, $"emp_{Guid.NewGuid():N}@acme.com", "Jane", "Doe", null);
        var employeeRole = new Role { Id = Guid.NewGuid(), Name = "Employee" };
        var userQuota = new UserStorageQuota
            { Id = Guid.NewGuid(), UserId = employee.Id, QuotaBytes = 100_000, UsedBytes = 0 };

        // Alloc on inactive provider A
        var allocAId = Guid.NewGuid();
        var allocA = new QuotaAllocation
        {
            Id = allocAId, TenantId = tenant.Id, OwnerKind = QuotaOwnerKind.User,
            OwnerId = employee.Id, StorageProviderId = providerA.Id,
            RootAllocationId = allocAId, GrantedBytes = 50_000, UsedBytes = 0,
            StorageProvider = providerA
        };

        // Alloc on active provider B
        var allocBId = Guid.NewGuid();
        var allocB = new QuotaAllocation
        {
            Id = allocBId, TenantId = tenant.Id, OwnerKind = QuotaOwnerKind.User,
            OwnerId = employee.Id, StorageProviderId = providerB.Id,
            RootAllocationId = allocBId, GrantedBytes = 50_000, UsedBytes = 0,
            StorageProvider = providerB
        };

        context.StorageProviders.AddRange(providerA, providerB);
        context.Tenants.Add(tenant);
        context.Departments.Add(dept);
        context.Users.Add(employee);
        context.Roles.Add(employeeRole);
        context.UserRoles.Add(new UserRole { Id = Guid.NewGuid(), UserId = employee.Id, RoleId = employeeRole.Id });
        context.QuotaAllocations.AddRange(allocA, allocB);
        context.UserStorageQuotas.Add(userQuota);
        await context.SaveChangesAsync();

        var svc = new QuotaPlacementService(context);
        var driveRef = new DriveRef(DriveKind.Personal, employee.Id, tenant.Id, dept.Id);

        // PickAsync should skip inactive provider A and select provider B
        var picked = await svc.PickAsync(driveRef, 100, CancellationToken.None);
        picked.StorageProviderId.Should().Be(providerB.Id);
    }

    // â”€â”€ Test 9 â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

    [Fact]
    public async Task Upload_IntoSharedFolderCreatedByFormerAdmin_ByCurrentAdmin_Succeeds()
    {
        // Folder has DriveKind=DepartmentShared, DriveOwnerId=formerAdmin's dept id.
        // Current DeptAdmin of same dept should be able to upload.
        using var context = TestDbContextFactory.Create();

        var provider = new StorageProvider
        {
            Id = Guid.NewGuid(), Name = "Local", Type = StorageProviderType.Local,
            TotalCapacityBytes = 1_000_000, IsActive = true
        };
        var tenant = new Tenant
        {
            Id = Guid.NewGuid(), Name = "Acme", Code = "ACME3",
            StorageQuotaBytes = 1_000_000
        };
        var dept = new Department
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "Finance", Code = "FIN",
            QuotaBytes = 500_000, SharedQuotaBytes = 500_000, IsActive = true
        };
        var currentAdmin = new User(tenant.Id, dept.Id, $"admin_{Guid.NewGuid():N}@acme.com", "Current", "Admin", null);
        var adminRole = new Role { Id = Guid.NewGuid(), Name = "DepartmentAdmin" };
        var userQuota = new UserStorageQuota
            { Id = Guid.NewGuid(), UserId = currentAdmin.Id, QuotaBytes = 100_000, UsedBytes = 0 };

        // Shared folder with DriveOwnerId = dept.Id (as DepartmentShared works)
        var sharedFolder = new Folder
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id,
            Name = "Shared Docs", DriveKind = DriveKind.DepartmentShared, DriveOwnerId = dept.Id
        };

        var allocId = Guid.NewGuid();
        var alloc = new QuotaAllocation
        {
            Id = allocId, TenantId = tenant.Id, OwnerKind = QuotaOwnerKind.DepartmentShared,
            OwnerId = dept.Id, StorageProviderId = provider.Id,
            RootAllocationId = allocId, GrantedBytes = 100_000, UsedBytes = 0,
            StorageProvider = provider
        };

        // Pre-seed ExternalFolder for the shared folder so EnsureFolderAsync returns immediately
        var sharedExtFolder = new ExternalFolder
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, StorageProviderId = provider.Id,
            NodeKind = ExternalFolderNodeKind.Folder, NodeId = sharedFolder.Id,
            ExternalFolderId = "shared-folder-ext-id"
        };

        context.StorageProviders.Add(provider);
        context.Tenants.Add(tenant);
        context.Departments.Add(dept);
        context.Users.Add(currentAdmin);
        context.Roles.Add(adminRole);
        context.UserRoles.Add(new UserRole
            { Id = Guid.NewGuid(), UserId = currentAdmin.Id, RoleId = adminRole.Id });
        context.Folders.Add(sharedFolder);
        context.QuotaAllocations.Add(alloc);
        context.UserStorageQuotas.Add(userQuota);
        context.ExternalFolders.Add(sharedExtFolder);
        await context.SaveChangesAsync();

        _currentUserMock.Setup(x => x.UserId).Returns(currentAdmin.Id);
        _currentUserMock.Setup(x => x.TenantId).Returns(tenant.Id);
        _currentUserMock.Setup(x => x.Role).Returns("DepartmentAdmin");
        _currentUserMock.Setup(x => x.DepartmentId).Returns(dept.Id);

        var storageMock = new Mock<IStorageService>();
        _storageFactoryMock.Setup(x => x.CreateService(It.IsAny<StorageProvider>()))
            .Returns(storageMock.As<IIntentObjectStorage>().As<IStorageService>().Object);
        storageMock.As<IIntentObjectStorage>()
            .Setup(x => x.UploadForIntentAsync(It.IsAny<Stream>(), It.IsAny<Guid>(),
                It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("shared-key");

        var security = new FileReadFixture(context, _currentUserMock);
        var handler = BuildHandler(context, security);

        using var stream = new MemoryStream(new byte[20]);
        var command = new UploadFileCommand
        {
            FileName = "shared_doc.pdf", ContentType = "application/pdf",
            FileSize = 20, FileStream = stream, FolderId = sharedFolder.Id
        };

        var result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue("current DeptAdmin should be able to upload into shared folder");
    }

    // â”€â”€ Test 10 â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

    [Fact]
    public async Task Release_DecrementsAllocationChain()
    {
        // Directly verifies that ReserveAllocationAsync increments chain counters
        // and ReleaseAllocationAsync (called by the purge path) decrements them back.
        using var context = TestDbContextFactory.Create();
        var (provider, tenant, dept, employee, _, alloc) = BuildStandardSetup(context);
        await context.SaveChangesAsync();

        var quota = new UploadQuota(context);

        // Reserve 500 bytes on the allocation
        await quota.ReserveAllocationAsync(alloc.Id, 500, CancellationToken.None);

        // Verify reservation recorded
        var afterReserve = await context.QuotaAllocations.FindAsync(alloc.Id);
        afterReserve!.UsedBytes.Should().Be(500);

        var tenantAfterReserve = await context.Tenants.FindAsync(tenant.Id);
        tenantAfterReserve!.StorageUsedBytes.Should().Be(500);

        // Now release (simulate purge)
        await quota.ReleaseAllocationAsync(alloc.Id, 500, CancellationToken.None);

        // Verify release decrements chain
        var afterRelease = await context.QuotaAllocations.FindAsync(alloc.Id);
        afterRelease!.UsedBytes.Should().Be(0);

        var tenantAfterRelease = await context.Tenants.FindAsync(tenant.Id);
        tenantAfterRelease!.StorageUsedBytes.Should().Be(0);
    }
}

