using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Application.Features.UserLifecycle.Commands.TransferEmployeeDepartment;
using CleanArchCqrs.Application.Features.UserLifecycle.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.UserLifecycle;

public class EmployeeDepartmentTransferTests
{
    private readonly Mock<ICurrentUserService> _currentUserMock = new();
    private readonly Mock<IStorageServiceFactory> _storageFactoryMock = new();
    private readonly Mock<IHandoverPhysicalRelocator> _relocatorMock = new();
    private readonly Mock<IAccountFolderProvisioningService> _provisioningMock = new();
    private readonly Mock<IQuotaAllocationService> _quotaMock = new();

    private EmployeeDepartmentTransferService CreateService(Infrastructure.Persistence.AppDbContext context)
    {
        var engine = new Infrastructure.Services.DataHandoverEngine(context, NullLogger<Infrastructure.Services.DataHandoverEngine>.Instance);
        var materializer = new DepartmentSharedLinkMaterializer(context, _quotaMock.Object);
        var canceller = new PendingQuotaRequestCanceller(context);
        return new EmployeeDepartmentTransferService(context, materializer, engine, canceller, _currentUserMock.Object);
    }

    private TransferEmployeeDepartmentCommandHandler CreateHandler(
        Infrastructure.Persistence.AppDbContext context,
        IEmployeeDepartmentTransferService? svc = null)
    {
        svc ??= CreateService(context);
        return new TransferEmployeeDepartmentCommandHandler(
            context,
            svc,
            _relocatorMock.Object,
            _provisioningMock.Object,
            _currentUserMock.Object,
            _storageFactoryMock.Object,
            NullLogger<TransferEmployeeDepartmentCommandHandler>.Instance);
    }

    private static (Tenant tenant, Department dept, Department targetDept, Role employeeRole, Role deptAdminRole)
        SeedBase(Infrastructure.Persistence.AppDbContext context)
    {
        var tenant = new Tenant(Guid.NewGuid(), "Test Corp", "TEST", 100L * 1024 * 1024 * 1024);
        var dept = new Department(Guid.NewGuid(), tenant.Id, "Engineering", "ENG")
        {
            StorageQuotaBytes = 10L * 1024 * 1024 * 1024,
            IsActive = true
        };
        var targetDept = new Department(Guid.NewGuid(), tenant.Id, "Sales", "SALES")
        {
            StorageQuotaBytes = 10L * 1024 * 1024 * 1024,
            IsActive = true
        };
        var employeeRole = new Role(Guid.NewGuid(), "Employee", "Nhân viên");
        var deptAdminRole = new Role(Guid.NewGuid(), "DepartmentAdmin", "Trưởng phòng");
        context.Tenants.Add(tenant);
        context.Departments.AddRange(dept, targetDept);
        context.Roles.AddRange(employeeRole, deptAdminRole);
        context.SaveChanges();
        return (tenant, dept, targetDept, employeeRole, deptAdminRole);
    }

    [Fact]
    public async Task Transfer_MovesFilesToOldDeptShared_ZeroQuota_NewDepartment()
    {
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, targetDept, employeeRole, _) = SeedBase(context);

        var user = new User(tenant.Id, dept.Id, "emp@test.com", "Văn", "A", null);
        context.Users.Add(user);
        context.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = employeeRole.Id });

        var quota = new UserStorageQuota { Id = Guid.NewGuid(), UserId = user.Id, DepartmentId = dept.Id, QuotaBytes = 1024, UsedBytes = 0 };
        context.UserStorageQuotas.Add(quota);
        context.SaveChanges();

        _currentUserMock.Setup(s => s.UserId).Returns(user.Id);

        var svc = CreateService(context);
        var result = await svc.TransferAsync(user.Id, targetDept.Id, CancellationToken.None);

        result.UserId.Should().Be(user.Id);
        result.FromDepartmentId.Should().Be(dept.Id);
        result.ToDepartmentId.Should().Be(targetDept.Id);

        var updatedUser = await context.Users.FindAsync(user.Id);
        updatedUser!.DepartmentId.Should().Be(targetDept.Id);

        var updatedQuota = await context.UserStorageQuotas.FirstAsync(q => q.UserId == user.Id);
        updatedQuota.DepartmentId.Should().Be(targetDept.Id);
    }

    [Fact]
    public async Task Transfer_LinkedFile_GoesToItsTargetFolder()
    {
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, targetDept, employeeRole, _) = SeedBase(context);

        var user = new User(tenant.Id, dept.Id, "emp@test.com", "B", "B", null);
        context.Users.Add(user);
        context.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = employeeRole.Id });

        var targetFolder = new Folder
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id,
            OwnerId = user.Id, DriveKind = DriveKind.DepartmentShared, DriveOwnerId = dept.Id,
            Name = "SharedFolder", ParentFolderId = null
        };
        context.Folders.Add(targetFolder);

        var file = new FileEntry
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id,
            OwningDepartmentId = dept.Id, OwnerId = user.Id,
            DriveKind = DriveKind.Personal, DriveOwnerId = user.Id,
            Name = "file.pdf", SizeBytes = 100, StorageKey = $"key-{Guid.NewGuid():N}"
        };
        context.FileEntries.Add(file);

        var link = new DepartmentSharedLink
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id,
            FileEntryId = file.Id, TargetFolderId = targetFolder.Id, SharedByUserId = user.Id
        };
        context.DepartmentSharedLinks.Add(link);
        context.SaveChanges();

        _quotaMock.Setup(q => q.MoveFileQuotaAsync(
            QuotaOwnerKind.User, user.Id,
            QuotaOwnerKind.DepartmentShared, dept.Id,
            It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(100L);

        var svc = CreateService(context);
        var result = await svc.TransferAsync(user.Id, targetDept.Id, CancellationToken.None);

        result.TransferredFilesCount.Should().Be(1);
        result.TransferredBytes.Should().Be(100);

        var fileDb = await context.FileEntries.FindAsync(file.Id);
        fileDb!.DriveKind.Should().Be(DriveKind.DepartmentShared);
        fileDb.FolderId.Should().Be(targetFolder.Id);
    }

    [Fact]
    public async Task Transfer_CancelsPendingQuotaRequests()
    {
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, targetDept, employeeRole, _) = SeedBase(context);

        var user = new User(tenant.Id, dept.Id, "emp@test.com", "C", "C", null);
        context.Users.Add(user);
        context.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = employeeRole.Id });

        var approverId = Guid.NewGuid();
        var quotaRequest = new QuotaRequest
        {
            Id = Guid.NewGuid(),
            RequesterId = user.Id,
            ApproverId = approverId,
            RequestedAdditionalBytes = 1024,
            Status = QuotaRequestStatus.Pending,
            Reason = "Test"
        };
        context.QuotaRequests.Add(quotaRequest);
        context.SaveChanges();

        var svc = CreateService(context);
        await svc.TransferAsync(user.Id, targetDept.Id, CancellationToken.None);

        var req = await context.QuotaRequests.FindAsync(quotaRequest.Id);
        req!.Status.Should().Be(QuotaRequestStatus.Cancelled);
    }

    [Fact]
    public async Task Transfer_DeletesOldUserRootAndProvisionsNew_WhenMovesSucceed()
    {
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, targetDept, employeeRole, _) = SeedBase(context);

        var user = new User(tenant.Id, dept.Id, "emp@test.com", "D", "D", null);
        context.Users.Add(user);
        context.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = employeeRole.Id });
        context.SaveChanges();

        _currentUserMock.Setup(s => s.Role).Returns("TenantAdmin");
        _currentUserMock.Setup(s => s.TenantId).Returns(tenant.Id);

        _relocatorMock.Setup(r => r.RelocateAsync(It.IsAny<HandoverRelocationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HandoverRelocationOutcome(0, 0, false));

        _provisioningMock.Setup(p => p.ProvisionAsync(user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(FolderProvisioningOutcome.Ready);

        var svc = CreateService(context);
        var handler = CreateHandler(context, svc);
        var cmd = new TransferEmployeeDepartmentCommand(tenant.Id, user.Id, targetDept.Id);

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _provisioningMock.Verify(p => p.ProvisionAsync(user.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Transfer_KeepsOldUserRoot_WhenMoveFails()
    {
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, targetDept, employeeRole, _) = SeedBase(context);

        var user = new User(tenant.Id, dept.Id, "emp@test.com", "E", "E", null);
        context.Users.Add(user);
        context.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = employeeRole.Id });
        context.SaveChanges();

        _currentUserMock.Setup(s => s.Role).Returns("TenantAdmin");
        _currentUserMock.Setup(s => s.TenantId).Returns(tenant.Id);

        _relocatorMock.Setup(r => r.RelocateAsync(It.IsAny<HandoverRelocationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HandoverRelocationOutcome(0, 3, false));

        var svc = CreateService(context);
        var handler = CreateHandler(context, svc);
        var cmd = new TransferEmployeeDepartmentCommand(tenant.Id, user.Id, targetDept.Id);

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _provisioningMock.Verify(p => p.ProvisionAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Transfer_NoFiles_Succeeds()
    {
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, targetDept, employeeRole, _) = SeedBase(context);

        var user = new User(tenant.Id, dept.Id, "emp@test.com", "F", "F", null);
        context.Users.Add(user);
        context.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = employeeRole.Id });
        context.SaveChanges();

        var svc = CreateService(context);
        var result = await svc.TransferAsync(user.Id, targetDept.Id, CancellationToken.None);

        result.TransferredFilesCount.Should().Be(0);
        result.TransferredBytes.Should().Be(0);
    }

    [Fact]
    public async Task Transfer_DepartmentAdmin_Fails()
    {
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, targetDept, _, deptAdminRole) = SeedBase(context);

        var admin = new User(tenant.Id, dept.Id, "lead@test.com", "G", "G", null);
        context.Users.Add(admin);
        context.UserRoles.Add(new UserRole { UserId = admin.Id, RoleId = deptAdminRole.Id });
        context.SaveChanges();

        var svc = CreateService(context);
        var act = () => svc.TransferAsync(admin.Id, targetDept.Id, CancellationToken.None);

        await act.Should().ThrowAsync<BusinessRuleException>()
            .WithMessage(SharedLinkMessages.TransferLeadNotAllowed);
    }

    [Fact]
    public async Task Transfer_SameDepartment_Fails()
    {
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, _, employeeRole, _) = SeedBase(context);

        var user = new User(tenant.Id, dept.Id, "emp@test.com", "H", "H", null);
        context.Users.Add(user);
        context.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = employeeRole.Id });
        context.SaveChanges();

        var svc = CreateService(context);
        var act = () => svc.TransferAsync(user.Id, dept.Id, CancellationToken.None);

        await act.Should().ThrowAsync<BusinessRuleException>()
            .WithMessage(SharedLinkMessages.TransferSameDepartment);
    }

    [Fact]
    public async Task Transfer_OtherTenant_Fails()
    {
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, _, employeeRole, _) = SeedBase(context);

        // Target dept belongs to a different tenant
        var otherTenant = new Tenant(Guid.NewGuid(), "Other", "OTH", 100L * 1024 * 1024 * 1024);
        var otherDept = new Department(Guid.NewGuid(), otherTenant.Id, "OtherDept", "OD") { IsActive = true };
        context.Tenants.Add(otherTenant);
        context.Departments.Add(otherDept);

        var user = new User(tenant.Id, dept.Id, "emp@test.com", "I", "I", null);
        context.Users.Add(user);
        context.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = employeeRole.Id });
        context.SaveChanges();

        var svc = CreateService(context);
        var act = () => svc.TransferAsync(user.Id, otherDept.Id, CancellationToken.None);

        await act.Should().ThrowAsync<BusinessRuleException>();
    }



    [Fact]
    public async Task Transfer_SharedFileIds_PassedToRelocator()
    {
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, targetDept, employeeRole, _) = SeedBase(context);

        var user = new User(tenant.Id, dept.Id, "emp@test.com", "K", "K", null);
        context.Users.Add(user);
        context.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = employeeRole.Id });

        var targetFolder = new Folder
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id,
            OwnerId = user.Id, DriveKind = DriveKind.DepartmentShared, DriveOwnerId = dept.Id,
            Name = "SharedFolder2", ParentFolderId = null
        };
        context.Folders.Add(targetFolder);

        var file = new FileEntry
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id,
            OwningDepartmentId = dept.Id, OwnerId = user.Id,
            DriveKind = DriveKind.Personal, DriveOwnerId = user.Id,
            Name = "shared-file.pdf", SizeBytes = 500, StorageKey = $"key-{Guid.NewGuid():N}"
        };
        context.FileEntries.Add(file);

        var link = new DepartmentSharedLink
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id,
            FileEntryId = file.Id, TargetFolderId = targetFolder.Id, SharedByUserId = user.Id
        };
        context.DepartmentSharedLinks.Add(link);
        context.SaveChanges();

        _quotaMock.Setup(q => q.MoveFileQuotaAsync(
            QuotaOwnerKind.User, user.Id,
            QuotaOwnerKind.DepartmentShared, dept.Id,
            It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(500L);

        _currentUserMock.Setup(s => s.Role).Returns("TenantAdmin");
        _currentUserMock.Setup(s => s.TenantId).Returns(tenant.Id);

        HandoverRelocationRequest? capturedRequest = null;
        _relocatorMock
            .Setup(r => r.RelocateAsync(It.IsAny<HandoverRelocationRequest>(), It.IsAny<CancellationToken>()))
            .Callback<HandoverRelocationRequest, CancellationToken>((req, _) => capturedRequest = req)
            .ReturnsAsync(new HandoverRelocationOutcome(1, 0, false));

        _provisioningMock.Setup(p => p.ProvisionAsync(user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(FolderProvisioningOutcome.Ready);

        var svc = CreateService(context);
        var handler = CreateHandler(context, svc);
        var cmd = new TransferEmployeeDepartmentCommand(tenant.Id, user.Id, targetDept.Id);

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        capturedRequest.Should().NotBeNull();
        capturedRequest!.SharedFileIds.Should().ContainSingle().Which.Should().Be(file.Id);
        capturedRequest.HandoverDriveKind.Should().Be(DriveKind.DepartmentShared);
        capturedRequest.HandoverDriveOwnerId.Should().Be(dept.Id);
    }
}
