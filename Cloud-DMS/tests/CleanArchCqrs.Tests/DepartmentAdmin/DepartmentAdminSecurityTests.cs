using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.AllocateUserStorageQuota;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.CreateEmployee;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.SetupDepartment;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Queries.GetDepartmentUsersStorageQuota;
using CleanArchCqrs.Application.Features.Departments;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using FluentValidation.TestHelper;
using Microsoft.Extensions.Logging;
using Moq;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CleanArchCqrs.Tests.DepartmentAdmin;

public class DepartmentAdminSecurityTests
{
    private readonly Mock<ICurrentUserService> _currentUserServiceMock = new();
    private readonly Mock<ILogger<AllocateUserStorageQuotaCommandHandler>> _loggerMock = new();
    private readonly Mock<IPasswordHasher> _passwordHasherMock = new();
    private readonly Mock<IEmailService> _emailServiceMock = new();
    private readonly Mock<ILogger<CreateEmployeeCommandHandler>> _createEmployeeLoggerMock = new();
    private readonly Mock<CleanArchCqrs.Application.Features.Quota.Services.IAccountFolderProvisioningService> _folderProvisioningMock = new();
    private readonly Mock<IDepartmentAuthority> _deptAuthorityMock = new();

    private static (Tenant tenantA, Tenant tenantB, Department deptA, Department deptB, User userInDeptA) SeedTestData(
        Infrastructure.Persistence.AppDbContext context)
    {
        var tenantA = new Tenant(Guid.NewGuid(), "Tenant Alpha", "ALPHA", 100L * 1024 * 1024 * 1024);
        var tenantB = new Tenant(Guid.NewGuid(), "Tenant Beta", "BETA", 100L * 1024 * 1024 * 1024);
        context.Tenants.AddRange(tenantA, tenantB);

        var deptA = new Department
        {
            Id = Guid.NewGuid(),
            TenantId = tenantA.Id,
            Name = "Phòng IT Alpha",
            Code = "IT-A",
            StorageQuotaBytes = 50L * 1024 * 1024 * 1024,
            StorageUsedBytes = 0,
            IsActive = true
        };

        var deptB = new Department
        {
            Id = Guid.NewGuid(),
            TenantId = tenantB.Id,
            Name = "Phòng IT Beta",
            Code = "IT-B",
            StorageQuotaBytes = 50L * 1024 * 1024 * 1024,
            StorageUsedBytes = 0,
            IsActive = true
        };
        context.Departments.AddRange(deptA, deptB);

        var userInDeptA = new User(tenantA.Id, deptA.Id, "emp.a@alpha.com", "Van", "Nguyen", null);
        context.Users.Add(userInDeptA);

        context.SaveChanges();
        return (tenantA, tenantB, deptA, deptB, userInDeptA);
    }

    [Fact]
    public async Task AllocateUserQuota_WhenTenantAdminTriesToModifyOtherTenantDepartment_ShouldReturnFailure()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenantA, tenantB, _, deptB, _) = SeedTestData(context);

        // Caller là TenantAdmin của Tenant Alpha — DepartmentAuthority từ chối cross-tenant
        _currentUserServiceMock.Setup(x => x.Role).Returns("TenantAdmin");
        _currentUserServiceMock.Setup(x => x.TenantId).Returns(tenantA.Id);
        _currentUserServiceMock.Setup(x => x.DepartmentId).Returns((Guid?)null);

        _deptAuthorityMock
            .Setup(a => a.EnsureCanActAsLeadAsync(deptB.Id, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DriveAccessDeniedException(DepartmentAuthorityMessages.NotVacant));

        var handler = new AllocateUserStorageQuotaCommandHandler(
            context,
            _currentUserServiceMock.Object,
            new QuotaAllocationService(context),
            Moq.Mock.Of<CleanArchCqrs.Application.Features.Quota.Locking.IQuotaLockMonitor>(),
            _deptAuthorityMock.Object,
            _loggerMock.Object);

        // Cố tình chỉnh phòng ban thuộc Tenant Beta
        var command = new AllocateUserStorageQuotaCommand(deptB.Id, Guid.NewGuid(), 1024);

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain(DepartmentAuthorityMessages.NotVacant);
    }

    [Fact]
    public async Task AllocateUserQuota_WhenDepartmentAdminTriesToModifyOtherDepartment_ShouldReturnFailure()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenantA, _, deptA, _, _) = SeedTestData(context);

        var deptA2 = new Department
        {
            Id = Guid.NewGuid(),
            TenantId = tenantA.Id,
            Name = "Phòng Nhân sự Alpha",
            Code = "HR-A",
            StorageQuotaBytes = 20L * 1024 * 1024 * 1024,
            IsActive = true
        };
        context.Departments.Add(deptA2);
        await context.SaveChangesAsync();

        // DepartmentAdmin của DeptA không có quyền với DeptA2
        _currentUserServiceMock.Setup(x => x.Role).Returns("DepartmentAdmin");
        _currentUserServiceMock.Setup(x => x.TenantId).Returns(tenantA.Id);
        _currentUserServiceMock.Setup(x => x.DepartmentId).Returns(deptA.Id);

        _deptAuthorityMock
            .Setup(a => a.EnsureCanActAsLeadAsync(deptA2.Id, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DriveAccessDeniedException(DepartmentAuthorityMessages.NotVacant));

        var handler = new AllocateUserStorageQuotaCommandHandler(
            context,
            _currentUserServiceMock.Object,
            new QuotaAllocationService(context),
            Moq.Mock.Of<CleanArchCqrs.Application.Features.Quota.Locking.IQuotaLockMonitor>(),
            _deptAuthorityMock.Object,
            _loggerMock.Object);

        // Cố tình chỉnh phòng ban Dept A2
        var command = new AllocateUserStorageQuotaCommand(deptA2.Id, Guid.NewGuid(), 1024);

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain(DepartmentAuthorityMessages.NotVacant);
    }

    [Fact]
    public async Task AllocateUserQuota_WhenCallerHasNoDepartmentId_ShouldReturnFailure()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenantA, _, deptA, _, _) = SeedTestData(context);

        // Caller không được xác thực đúng vai trò
        _currentUserServiceMock.Setup(x => x.Role).Returns("DepartmentAdmin");
        _currentUserServiceMock.Setup(x => x.TenantId).Returns(tenantA.Id);
        _currentUserServiceMock.Setup(x => x.DepartmentId).Returns((Guid?)null);

        _deptAuthorityMock
            .Setup(a => a.EnsureCanActAsLeadAsync(deptA.Id, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DriveAccessDeniedException(DepartmentAuthorityMessages.NotVacant));

        var handler = new AllocateUserStorageQuotaCommandHandler(
            context,
            _currentUserServiceMock.Object,
            new QuotaAllocationService(context),
            Moq.Mock.Of<CleanArchCqrs.Application.Features.Quota.Locking.IQuotaLockMonitor>(),
            _deptAuthorityMock.Object,
            _loggerMock.Object);

        var command = new AllocateUserStorageQuotaCommand(deptA.Id, Guid.NewGuid(), 1024);

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain(DepartmentAuthorityMessages.NotVacant);
    }

    [Fact]
    public async Task AllocateUserQuota_WhenUserDoesNotBelongToDepartment_ShouldReturnFailure()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenantA, _, deptA, _, _) = SeedTestData(context);

        var deptA2 = new Department
        {
            Id = Guid.NewGuid(),
            TenantId = tenantA.Id,
            Name = "Phòng Kế toán Alpha",
            Code = "ACC-A",
            StorageQuotaBytes = 20L * 1024 * 1024 * 1024,
            IsActive = true
        };
        // User thuộc deptA2
        var userInOtherDept = new User(tenantA.Id, deptA2.Id, "user.other@alpha.com", "Thi", "Tran", null);
        context.Departments.Add(deptA2);
        context.Users.Add(userInOtherDept);
        await context.SaveChangesAsync();

        _currentUserServiceMock.Setup(x => x.Role).Returns("TenantAdmin");
        _currentUserServiceMock.Setup(x => x.TenantId).Returns(tenantA.Id);

        // deptA không có TP → TenantAdmin được phép (InterimTenantAdmin)
        _deptAuthorityMock
            .Setup(a => a.EnsureCanActAsLeadAsync(deptA.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(DepartmentActingRole.InterimTenantAdmin);

        var handler = new AllocateUserStorageQuotaCommandHandler(
            context,
            _currentUserServiceMock.Object,
            new QuotaAllocationService(context),
            Moq.Mock.Of<CleanArchCqrs.Application.Features.Quota.Locking.IQuotaLockMonitor>(),
            _deptAuthorityMock.Object,
            _loggerMock.Object);

        // Cố tình gán quota của DeptA cho User thuộc DeptA2
        var command = new AllocateUserStorageQuotaCommand(deptA.Id, userInOtherDept.Id, 1024);

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("Người dùng không thuộc phòng ban được chỉ định.");
    }

    [Fact]
    public async Task GetDepartmentUsersQuota_WhenAccessingOtherTenantDepartment_ShouldReturnFailure()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenantA, _, _, deptB, _) = SeedTestData(context);

        // Nhân viên không có quyền — DepartmentAuthority từ chối
        _currentUserServiceMock.Setup(x => x.Role).Returns("Employee");
        _currentUserServiceMock.Setup(x => x.TenantId).Returns(tenantA.Id);
        _currentUserServiceMock.Setup(x => x.DepartmentId).Returns((Guid?)null);

        _deptAuthorityMock
            .Setup(a => a.EnsureCanActAsLeadAsync(deptB.Id, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DriveAccessDeniedException(DepartmentAuthorityMessages.NotVacant));

        var handler = new GetDepartmentUsersStorageQuotaQueryHandler(
            context,
            _currentUserServiceMock.Object,
            _deptAuthorityMock.Object);

        var query = new GetDepartmentUsersStorageQuotaQuery(deptB.Id);

        // Act
        var result = await handler.Handle(query, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain(DepartmentAuthorityMessages.NotVacant);
    }

    [Fact]
    public async Task GetDepartmentUsersQuota_WhenCallerHasNoDepartmentId_ShouldReturnFailure()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenantA, _, deptA, _, _) = SeedTestData(context);

        // Nhân viên không có quyền — DepartmentAuthority từ chối
        _currentUserServiceMock.Setup(x => x.Role).Returns("Employee");
        _currentUserServiceMock.Setup(x => x.TenantId).Returns(tenantA.Id);
        _currentUserServiceMock.Setup(x => x.DepartmentId).Returns((Guid?)null);

        _deptAuthorityMock
            .Setup(a => a.EnsureCanActAsLeadAsync(deptA.Id, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DriveAccessDeniedException(DepartmentAuthorityMessages.NotVacant));

        var handler = new GetDepartmentUsersStorageQuotaQueryHandler(
            context,
            _currentUserServiceMock.Object,
            _deptAuthorityMock.Object);

        var query = new GetDepartmentUsersStorageQuotaQuery(deptA.Id);

        // Act
        var result = await handler.Handle(query, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain(DepartmentAuthorityMessages.NotVacant);
    }

    [Fact]
    public void CreateEmployeeCommandValidator_WhenStorageQuotaNegative_ShouldHaveValidationError()
    {
        // Arrange
        var validator = new CreateEmployeeCommandValidator();
        var command = new CreateEmployeeCommand
        {
            DepartmentId = Guid.NewGuid(),
            Email = "emp@test.com",
            FirstName = "Van",
            LastName = "Nguyen",
            StorageQuotaBytes = -500
        };

        // Act
        var result = validator.TestValidate(command);

        // Assert
        result.ShouldHaveValidationErrorFor(x => x.StorageQuotaBytes)
            .WithErrorMessage("Hạn mức lưu trữ không được là số âm.");
    }

    [Fact]
    public void SetupDepartmentCommandValidator_WhenCodeContainsInvalidChars_ShouldHaveValidationError()
    {
        // Arrange
        var validator = new SetupDepartmentCommandValidator();
        var command = new SetupDepartmentCommand
        {
            Name = "Phòng IT",
            Code = "IT DEPT!", // Chứa khoảng trắng và dấu !
            Description = "Mô tả",
            AdminPersonalQuotaGB = 1
        };

        // Act
        var result = validator.TestValidate(command);

        // Assert
        result.ShouldHaveValidationErrorFor(x => x.Code);
    }

    [Fact]
    public async Task SetupDepartment_WhenAdminQuotaAssigned_ShouldSucceedAndDistributeQuota()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var tenant = new Tenant(Guid.NewGuid(), "Tenant Test", "TEST", 100L * 1024 * 1024 * 1024);
        context.Tenants.Add(tenant);

        var deptAdminRole = new Role(Guid.NewGuid(), "DepartmentAdmin", "Trưởng phòng");
        context.Roles.Add(deptAdminRole);

        var user = new User(tenant.Id, null, "admin@test.com", "Admin", "User", null);
        user.UserRoles.Add(new UserRole(Guid.NewGuid(), user.Id, deptAdminRole.Id) { Role = deptAdminRole, User = user });
        context.Users.Add(user);

        var provider = new StorageProvider("TestProvider", StorageProviderType.Local, "enc", 100L * 1024 * 1024 * 1024, 0, null);
        context.StorageProviders.Add(provider);

        var tenantAllocId = Guid.NewGuid();
        context.QuotaAllocations.Add(new QuotaAllocation
        {
            Id = tenantAllocId,
            TenantId = tenant.Id,
            OwnerKind = QuotaOwnerKind.Tenant,
            OwnerId = tenant.Id,
            StorageProviderId = provider.Id,
            StorageProvider = provider,
            RootAllocationId = tenantAllocId,
            GrantedBytes = 50L * 1024 * 1024 * 1024,
            AllocatedToChildrenBytes = 0,
            UsedBytes = 0
        });

        // Bản ghi QuotaBytes trong ví tạm được TenantAdmin cấp 10 GB
        var adminQuota = new UserStorageQuota
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            QuotaBytes = 10L * 1024 * 1024 * 1024,
            UsedBytes = 0
        };
        context.UserStorageQuotas.Add(adminQuota);
        await context.SaveChangesAsync();

        _currentUserServiceMock.Setup(x => x.UserId).Returns(user.Id);
        _currentUserServiceMock.Setup(x => x.TenantId).Returns(tenant.Id);

        var handler = new SetupDepartmentCommandHandler(context, _currentUserServiceMock.Object,
            Mock.Of<CleanArchCqrs.Application.Features.Quota.Services.IAccountFolderProvisioningService>(),
            new QuotaAllocationService(context),
            new CleanArchCqrs.Application.Features.Quota.Services.PendingQuotaRequestCanceller(context),
            Mock.Of<CleanArchCqrs.Application.Common.Interfaces.IQuotaNotificationService>());
        var command = new SetupDepartmentCommand
        {
            Name = "Bo béo",
            Code = "BO",
            Description = "Phòng ban test",
            AdminPersonalQuotaGB = 4
        };

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue(result.Error);
        result.Value.Should().NotBeNull();
        result.Value.StorageQuotaBytes.Should().Be(10L * 1024 * 1024 * 1024); // 10 GB
        result.Value.Name.Should().Be("Bo béo");
        result.Value.Code.Should().Be("BO");

        // Trưởng phòng đã được cập nhật
        user.DepartmentId.Should().Be(result.Value.Id);
        adminQuota.QuotaBytes.Should().Be(4L * 1024 * 1024 * 1024); // Giữ lại 4 GB
        adminQuota.DepartmentId.Should().Be(result.Value.Id);

        // QuotaAllocations được tạo đầy đủ cho Department và User
        var deptAllocs = context.QuotaAllocations.Where(a => a.OwnerKind == QuotaOwnerKind.Department && a.OwnerId == result.Value.Id).ToList();
        deptAllocs.Should().NotBeEmpty();
        deptAllocs.Sum(a => a.GrantedBytes).Should().Be(10L * 1024 * 1024 * 1024);

        var userAllocs = context.QuotaAllocations.Where(a => a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == user.Id).ToList();
        userAllocs.Should().NotBeEmpty();
        userAllocs.Sum(a => a.GrantedBytes).Should().Be(4L * 1024 * 1024 * 1024);

        // Upload PickAsync xác nhận chọn được QuotaAllocation lá vừa tạo thành công, không bị lỗi count == 0
        var placement = new QuotaPlacementService(context);
        var driveRef = new CleanArchCqrs.Application.Features.Drive.Services.DriveRef(DriveKind.Personal, user.Id, tenant.Id, result.Value.Id);
        var picked = await placement.PickAsync(driveRef, 1024L * 1024, CancellationToken.None);
        picked.Should().NotBeNull();
        picked.OwnerKind.Should().Be(QuotaOwnerKind.User);
        picked.OwnerId.Should().Be(user.Id);
    }

    [Fact]
    public async Task GetDepartmentSetupInfo_WhenAdminQuotaAssigned_ShouldReturnAssignedQuota()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var tenant = new Tenant(Guid.NewGuid(), "Tenant Test", "TEST", 100L * 1024 * 1024 * 1024);
        context.Tenants.Add(tenant);

        var deptAdminRole = new Role(Guid.NewGuid(), "DepartmentAdmin", "Trưởng phòng");
        context.Roles.Add(deptAdminRole);

        var user = new User(tenant.Id, null, "admin@test.com", "Admin", "User", null);
        user.UserRoles.Add(new UserRole(Guid.NewGuid(), user.Id, deptAdminRole.Id) { Role = deptAdminRole, User = user });
        context.Users.Add(user);

        var adminQuota = new UserStorageQuota
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            QuotaBytes = 10L * 1024 * 1024 * 1024,
            UsedBytes = 0
        };
        context.UserStorageQuotas.Add(adminQuota);
        await context.SaveChangesAsync();

        _currentUserServiceMock.Setup(x => x.UserId).Returns(user.Id);
        _currentUserServiceMock.Setup(x => x.TenantId).Returns(tenant.Id);

        var handler = new CleanArchCqrs.Application.Features.DepartmentAdmin.Queries.GetDepartmentSetupInfo.GetDepartmentSetupInfoQueryHandler(
            context, _currentUserServiceMock.Object);

        // Act
        var result = await handler.Handle(
            new CleanArchCqrs.Application.Features.DepartmentAdmin.Queries.GetDepartmentSetupInfo.GetDepartmentSetupInfoQuery(),
            CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.AssignedQuotaGB.Should().Be(10.0);
        result.Value.AssignedQuotaBytes.Should().Be(10L * 1024 * 1024 * 1024);
    }

    [Fact]
    public async Task SetupDepartment_WhenAdminHasNoQuota_ShouldReturnFailure()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var tenant = new Tenant(Guid.NewGuid(), "Tenant Test", "TEST", 100L * 1024 * 1024 * 1024);
        context.Tenants.Add(tenant);

        var deptAdminRole = new Role(Guid.NewGuid(), "DepartmentAdmin", "Trưởng phòng");
        context.Roles.Add(deptAdminRole);

        var user = new User(tenant.Id, null, "admin@test.com", "Admin", "User", null);
        user.UserRoles.Add(new UserRole(Guid.NewGuid(), user.Id, deptAdminRole.Id) { Role = deptAdminRole, User = user });
        context.Users.Add(user);

        var zeroQuota = new UserStorageQuota
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            QuotaBytes = 0,
            UsedBytes = 0
        };
        context.UserStorageQuotas.Add(zeroQuota);
        await context.SaveChangesAsync();

        _currentUserServiceMock.Setup(x => x.UserId).Returns(user.Id);
        _currentUserServiceMock.Setup(x => x.TenantId).Returns(tenant.Id);

        var handler = new SetupDepartmentCommandHandler(context, _currentUserServiceMock.Object,
            Mock.Of<CleanArchCqrs.Application.Features.Quota.Services.IAccountFolderProvisioningService>(),
            new QuotaAllocationService(context),
            new CleanArchCqrs.Application.Features.Quota.Services.PendingQuotaRequestCanceller(context),
            Mock.Of<CleanArchCqrs.Application.Common.Interfaces.IQuotaNotificationService>());
        var command = new SetupDepartmentCommand
        {
            Name = "Bo béo",
            Code = "BO",
            Description = "Phòng ban test",
            AdminPersonalQuotaGB = 2
        };

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("chưa được cấp hạn mức lưu trữ");
    }

    [Fact]
    public async Task GetAuditLogs_WhenManagerAccessesOtherDepartmentLogs_ShouldReturnFailure()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenantA, _, deptA, deptB, _) = SeedTestData(context);

        // Caller là Manager thuộc Phòng ban A
        _currentUserServiceMock.Setup(x => x.Role).Returns("Manager");
        _currentUserServiceMock.Setup(x => x.TenantId).Returns(tenantA.Id);
        _currentUserServiceMock.Setup(x => x.DepartmentId).Returns(deptA.Id);

        var handler = new CleanArchCqrs.Application.Features.AuditLogs.Queries.GetAuditLogs.GetAuditLogsQueryHandler(
            context,
            _currentUserServiceMock.Object);

        // Cố tình tra cứu Audit Log của Phòng ban B
        var query = new CleanArchCqrs.Application.Features.AuditLogs.Queries.GetAuditLogs.GetAuditLogsQuery
        {
            DepartmentId = deptB.Id
        };

        // Act
        var result = await handler.Handle(query, CancellationToken.None);

        // Assert: Bắt buộc từ chối IDOR
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("Bạn không có quyền truy cập nhật ký hoạt động của phòng ban khác.");
    }

    [Fact]
    public async Task GetAuditLogs_WhenManagerAccessesOwnDepartmentLogs_ShouldSucceed()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenantA, _, deptA, _, _) = SeedTestData(context);

        // Caller là Manager thuộc Phòng ban A
        _currentUserServiceMock.Setup(x => x.Role).Returns("Manager");
        _currentUserServiceMock.Setup(x => x.TenantId).Returns(tenantA.Id);
        _currentUserServiceMock.Setup(x => x.DepartmentId).Returns(deptA.Id);

        var handler = new CleanArchCqrs.Application.Features.AuditLogs.Queries.GetAuditLogs.GetAuditLogsQueryHandler(
            context,
            _currentUserServiceMock.Object);

        // Tra cứu đúng Audit Log của Phòng ban A
        var query = new CleanArchCqrs.Application.Features.AuditLogs.Queries.GetAuditLogs.GetAuditLogsQuery
        {
            DepartmentId = deptA.Id
        };

        // Act
        var result = await handler.Handle(query, CancellationToken.None);

        // Assert: Thành công
        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task CreateEmployee_WhenValid_ProvisionsFolder_AndSucceeds()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenantA, _, deptA, _, _) = SeedTestData(context);

        var employeeRole = new Role(Guid.NewGuid(), "Employee", "Nhân viên");
        context.Roles.Add(employeeRole);
        await context.SaveChangesAsync();

        _currentUserServiceMock.Setup(x => x.Role).Returns("DepartmentAdmin");
        _currentUserServiceMock.Setup(x => x.TenantId).Returns(tenantA.Id);
        _currentUserServiceMock.Setup(x => x.DepartmentId).Returns(deptA.Id);
        _currentUserServiceMock.Setup(x => x.UserId).Returns(Guid.NewGuid());

        _passwordHasherMock.Setup(p => p.HashPassword(It.IsAny<string>())).Returns("hashed_pwd");

        var handler = new CreateEmployeeCommandHandler(
            context,
            _emailServiceMock.Object,
            _currentUserServiceMock.Object,
            _folderProvisioningMock.Object,
            Mock.Of<CleanArchCqrs.Application.Features.Quota.Allocation.IQuotaAllocationService>(),
            _deptAuthorityMock.Object,
            _createEmployeeLoggerMock.Object);

        var command = new CreateEmployeeCommand
        {
            DepartmentId = deptA.Id,
            Email = "employee.b@alpha.com",
            FirstName = "Van B",
            LastName = "Nguyen",
            StorageQuotaBytes = null  // 0 quota — test focuses on folder provisioning
        };

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value.User.Email.Should().Be("employee.b@alpha.com");

        // T-34: folder vật lý được cấp qua IAccountFolderProvisioningService, không còn tạo trực tiếp trong handler
        _folderProvisioningMock.Verify(
            f => f.ProvisionAsync(result.Value.User.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CreateEmployee_WhenQuotaExceedsAvailableInDept_ReturnsFailure()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenantA, _, deptA, _, _) = SeedTestData(context);
        // deptA có 50 GB

        var employeeRole = new Role(Guid.NewGuid(), "Employee", "Nhân viên");
        context.Roles.Add(employeeRole);
        await context.SaveChangesAsync();

        _passwordHasherMock.Setup(p => p.HashPassword(It.IsAny<string>())).Returns("hashed_pwd");
        _currentUserServiceMock.Setup(x => x.Role).Returns("DepartmentAdmin");
        _currentUserServiceMock.Setup(x => x.TenantId).Returns(tenantA.Id);
        _currentUserServiceMock.Setup(x => x.DepartmentId).Returns(deptA.Id);
        _currentUserServiceMock.Setup(x => x.UserId).Returns(Guid.NewGuid());

        // Dùng service thực — phòng ban không có QuotaAllocations → SetTotalAsync sẽ ném BusinessRuleException
        var handler = new CreateEmployeeCommandHandler(
            context,
            _emailServiceMock.Object,
            _currentUserServiceMock.Object,
            _folderProvisioningMock.Object,
            new CleanArchCqrs.Application.Features.Quota.Allocation.QuotaAllocationService(context),
            _deptAuthorityMock.Object,
            _createEmployeeLoggerMock.Object);

        var command = new CreateEmployeeCommand
        {
            DepartmentId = deptA.Id,
            Email = "emp.overquota@alpha.com",
            FirstName = "Van E",
            LastName = "Nguyen",
            StorageQuotaBytes = 60L * 1024 * 1024 * 1024 // 60 GB > 50 GB
        };

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert — quota overflow → BusinessRuleException propagates out of strategy, handler returns message trực tiếp
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("hạn mức");
    }
}
