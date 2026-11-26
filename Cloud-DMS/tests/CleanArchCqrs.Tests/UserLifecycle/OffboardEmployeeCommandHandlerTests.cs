using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Locking;
using CleanArchCqrs.Application.Features.UserLifecycle.Commands.OffboardEmployee;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.UserLifecycle;

public partial class OffboardEmployeeCommandHandlerTests
{
    private readonly Mock<ICurrentUserService> _currentUserServiceMock = new();
    private readonly Mock<IPasswordHasher> _passwordHasherMock = new();
    private readonly Mock<IEmailService> _emailServiceMock = new();
    private readonly Mock<IQuotaAllocationService> _quotaAllocationServiceMock = new();
    private readonly Mock<IPhysicalMoveService> _physicalMoveServiceMock = new();
    private readonly Mock<IStorageServiceFactory> _storageServiceFactoryMock = new();
    private readonly Mock<ILogger<OffboardEmployeeCommandHandler>> _loggerMock = new();

    private OffboardEmployeeCommandHandler CreateHandler(Infrastructure.Persistence.AppDbContext context) =>
        new(context,
            _currentUserServiceMock.Object,
            _emailServiceMock.Object,
            _quotaAllocationServiceMock.Object,
            _physicalMoveServiceMock.Object,
            _storageServiceFactoryMock.Object,
            new Infrastructure.Services.DataHandoverEngine(context, NullLogger<Infrastructure.Services.DataHandoverEngine>.Instance),
            Mock.Of<IQuotaLockMonitor>(),
            Mock.Of<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>(),
            _loggerMock.Object);

    private static (Tenant tenant, Department dept, Department otherDept, Role deptAdminRole, Role employeeRole) SeedBaseData(Infrastructure.Persistence.AppDbContext context)
    {
        var tenant = new Tenant(Guid.NewGuid(), "Acme Corp", "ACME", 100L * 1024 * 1024 * 1024);
        context.Tenants.Add(tenant);

        var dept = new Department(Guid.NewGuid(), tenant.Id, "Phòng Kỹ Thuật", "TECH")
        {
            StorageQuotaBytes = 50L * 1024 * 1024 * 1024,
            StorageUsedBytes = 5L * 1024 * 1024 * 1024
        };
        var otherDept = new Department(Guid.NewGuid(), tenant.Id, "Phòng Kinh Doanh", "SALES")
        {
            StorageQuotaBytes = 30L * 1024 * 1024 * 1024,
            StorageUsedBytes = 2L * 1024 * 1024 * 1024
        };
        context.Departments.AddRange(dept, otherDept);

        var deptAdminRole = new Role(Guid.NewGuid(), "DepartmentAdmin", "Trưởng phòng");
        var employeeRole = new Role(Guid.NewGuid(), "Employee", "Nhân viên");
        context.Roles.AddRange(deptAdminRole, employeeRole);

        context.SaveChanges();
        return (tenant, dept, otherDept, deptAdminRole, employeeRole);
    }

    [Fact]
    public async Task Handle_DesignatedColleague_Success_TransfersToDepartmentShared_CreatesFolderGrant_PreservesRoleAndQuota()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, _, deptAdminRole, employeeRole) = SeedBaseData(context);

        // Caller là Trưởng phòng
        var callerAdmin = new User(tenant.Id, dept.Id, "lead@acme.com", "Trưởng", "Phòng", "0901111111");
        context.Users.Add(callerAdmin);
        context.UserRoles.Add(new UserRole { UserId = callerAdmin.Id, RoleId = deptAdminRole.Id });

        _currentUserServiceMock.Setup(s => s.IsAuthenticated).Returns(true);
        _currentUserServiceMock.Setup(s => s.TenantId).Returns(tenant.Id);
        _currentUserServiceMock.Setup(s => s.UserId).Returns(callerAdmin.Id);

        // Nhân viên nghỉ việc (có 1 folder, 1 file, 1 quota)
        var employee = new User(tenant.Id, dept.Id, "dev_old@acme.com", "Văn A", "Nguyễn", "0902222222");
        context.Users.Add(employee);
        context.UserRoles.Add(new UserRole { UserId = employee.Id, RoleId = employeeRole.Id });

        var empQuota = new UserStorageQuota
        {
            Id = Guid.NewGuid(),
            UserId = employee.Id,
            DepartmentId = dept.Id,
            QuotaBytes = 10L * 1024 * 1024 * 1024,
            UsedBytes = 1L * 1024 * 1024 * 1024
        };
        context.UserStorageQuotas.Add(empQuota);

        var empFolder = new Folder
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            OwnerId = employee.Id,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = employee.Id,
            Name = "TaiLieuDuAn",
            ParentFolderId = null
        };
        context.Folders.Add(empFolder);

        var empFile = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            OwningDepartmentId = dept.Id,
            OwnerId = employee.Id,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = employee.Id,
            FolderId = empFolder.Id,
            Name = "BaoCao.docx",
            SizeBytes = 2048,
            StorageKey = "k_report_1"
        };
        context.FileEntries.Add(empFile);

        // Đồng nghiệp tiếp nhận trong cùng phòng ban
        var colleague = new User(tenant.Id, dept.Id, "dev_colleague@acme.com", "Văn B", "Trần", "0903333333");
        context.Users.Add(colleague);
        context.UserRoles.Add(new UserRole { UserId = colleague.Id, RoleId = employeeRole.Id });

        var colleagueQuota = new UserStorageQuota
        {
            Id = Guid.NewGuid(),
            UserId = colleague.Id,
            DepartmentId = dept.Id,
            QuotaBytes = 10L * 1024 * 1024 * 1024,
            UsedBytes = 2L * 1024 * 1024 * 1024
        };
        context.UserStorageQuotas.Add(colleagueQuota);

        await context.SaveChangesAsync();

        var handler = CreateHandler(context);
        var command = new OffboardEmployeeCommand(
            TenantId: tenant.Id,
            EmployeeId: employee.Id,
            TargetUserId: colleague.Id,
            HandoverReason: "Chuyển giao cho đồng nghiệp cùng phòng phụ trách dự án"
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value.Scenario.Should().Be(EmployeeHandoverScenario.DesignatedColleague);
        result.Value.TargetUserId.Should().Be(colleague.Id);
        result.Value.TransferredFilesCount.Should().Be(1);
        result.Value.TransferredFoldersCount.Should().Be(1);

        // 1. Employee cũ bị vô hiệu hóa, tăng AuthVersion
        var oldEmpDb = await context.Users.FindAsync(employee.Id);
        oldEmpDb!.IsActive.Should().BeFalse();
        oldEmpDb.AuthorizationVersion.Should().Be(2);

        // 2. Thu hồi Quota về Quỹ phòng ban qua TransferOwnerAsync
        _quotaAllocationServiceMock.Verify(s => s.TransferOwnerAsync(
            QuotaOwnerKind.User,
            employee.Id,
            QuotaOwnerKind.DepartmentShared,
            dept.Id,
            It.IsAny<CancellationToken>()), Times.Once);

        // 3. Thư mục và file đã chuyển về Kho chung phòng ban
        var handoverFolder = await context.Folders.FindAsync(result.Value.HandoverFolderId);
        handoverFolder.Should().NotBeNull();
        handoverFolder!.DriveKind.Should().Be(DriveKind.DepartmentShared);
        handoverFolder.DriveOwnerId.Should().Be(dept.Id);

        var folderDb = await context.Folders.FindAsync(empFolder.Id);
        folderDb!.DriveKind.Should().Be(DriveKind.DepartmentShared);
        folderDb.DriveOwnerId.Should().Be(dept.Id);
        folderDb.ParentFolderId.Should().Be(handoverFolder.Id);

        var fileDb = await context.FileEntries.FindAsync(empFile.Id);
        fileDb!.DriveKind.Should().Be(DriveKind.DepartmentShared);
        fileDb.DriveOwnerId.Should().Be(dept.Id);

        var folderGrant = await context.ResourceGrants.SingleAsync(g => g.ResourceId == result.Value.HandoverFolderId);
        folderGrant.ResourceKind.Should().Be(ResourceKind.Folder);
        folderGrant.PrincipalId.Should().Be(colleague.Id);
        folderGrant.Role.Should().Be(ResourceRole.Viewer);
        context.FileShares.Should().BeEmpty();
        // 5. Đồng nghiệp VẪN GIỮ NGUYÊN role Employee, không thăng chức
        var colleagueRoles = await context.UserRoles.Where(ur => ur.UserId == colleague.Id).ToListAsync();
        colleagueRoles.Should().HaveCount(1);
        colleagueRoles.First().RoleId.Should().Be(employeeRole.Id);

        // 6. Quota cá nhân đồng nghiệp không bị xáo trộn
        var colleagueQuotaDb = await context.UserStorageQuotas.FindAsync(colleagueQuota.Id);
        colleagueQuotaDb!.QuotaBytes.Should().Be(10L * 1024 * 1024 * 1024);
        colleagueQuotaDb.UsedBytes.Should().Be(2L * 1024 * 1024 * 1024);
    }

    [Fact]
    public async Task Handle_DepartmentAdminCustody_Success_TransfersToDepartmentShared_CustodyByDeptAdmin()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, _, deptAdminRole, employeeRole) = SeedBaseData(context);

        var callerAdmin = new User(tenant.Id, dept.Id, "lead@acme.com", "Trưởng", "Phòng", "0901111111");
        context.Users.Add(callerAdmin);
        context.UserRoles.Add(new UserRole { UserId = callerAdmin.Id, RoleId = deptAdminRole.Id });

        _currentUserServiceMock.Setup(s => s.IsAuthenticated).Returns(true);
        _currentUserServiceMock.Setup(s => s.TenantId).Returns(tenant.Id);
        _currentUserServiceMock.Setup(s => s.UserId).Returns(callerAdmin.Id);

        var employee = new User(tenant.Id, dept.Id, "dev@acme.com", "Văn A", "Nguyễn", "0902222222");
        context.Users.Add(employee);
        context.UserRoles.Add(new UserRole { UserId = employee.Id, RoleId = employeeRole.Id });

        await context.SaveChangesAsync();

        var handler = CreateHandler(context);
        var command = new OffboardEmployeeCommand(
            TenantId: tenant.Id,
            EmployeeId: employee.Id,
            TargetUserId: callerAdmin.Id, // Chỉ định Trưởng phòng tạm giữ (Custody)
            HandoverReason: "Bàn giao cho Trưởng phòng tạm giữ khi chưa có người thay thế"
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.Scenario.Should().Be(EmployeeHandoverScenario.DepartmentAdminCustody);
        result.Value.TargetUserId.Should().Be(callerAdmin.Id);

        // Đảm bảo không tạo thêm FileShare riêng vì Trưởng phòng đã quản lý trực tiếp Shared Drive
        var fileSharesCount = await context.FileShares.CountAsync(fs => fs.SharedWithUserId == callerAdmin.Id);
        fileSharesCount.Should().Be(0);
        context.ResourceGrants.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_InviteNewEmployee_Success_CreatesUser_GeneratesToken_SendsEmail()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, _, deptAdminRole, employeeRole) = SeedBaseData(context);

        var callerAdmin = new User(tenant.Id, dept.Id, "lead@acme.com", "Trưởng", "Phòng", "0901111111");
        context.Users.Add(callerAdmin);
        context.UserRoles.Add(new UserRole { UserId = callerAdmin.Id, RoleId = deptAdminRole.Id });

        _currentUserServiceMock.Setup(s => s.IsAuthenticated).Returns(true);
        _currentUserServiceMock.Setup(s => s.TenantId).Returns(tenant.Id);
        _currentUserServiceMock.Setup(s => s.UserId).Returns(callerAdmin.Id);


        var employee = new User(tenant.Id, dept.Id, "dev_old@acme.com", "Văn A", "Nguyễn", "0902222222");
        context.Users.Add(employee);
        context.UserRoles.Add(new UserRole { UserId = employee.Id, RoleId = employeeRole.Id });

        var empFile = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            OwningDepartmentId = dept.Id,
            OwnerId = employee.Id,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = employee.Id,
            Name = "DacTaNghiepVu.pdf",
            SizeBytes = 4096,
            StorageKey = "k_pdf"
        };
        context.FileEntries.Add(empFile);
        await context.SaveChangesAsync();

        var handler = CreateHandler(context);
        var command = new OffboardEmployeeCommand(
            TenantId: tenant.Id,
            EmployeeId: employee.Id,
            NewEmployeeEmail: "fresher_new@acme.com",
            NewEmployeeFirstName: "Bảo",
            NewEmployeeLastName: "Lê",
            NewEmployeePhoneNumber: "0904444444",
            HandoverReason: "Mời nhân sự mới kế thừa tài liệu"
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.Scenario.Should().Be(EmployeeHandoverScenario.InviteNewEmployee);

        // Kiểm tra User mới được tạo
        var newUser = await context.Users.FirstOrDefaultAsync(u => u.Email == "fresher_new@acme.com");
        newUser.Should().NotBeNull();
        newUser!.IsActive.Should().BeTrue(); // IsActive=true so Auth can process invitation acceptance
        newUser.DepartmentId.Should().Be(dept.Id);

        // DMS không lưu token; EmailVerificationToken đã bị xóa khỏi DMS (SSO port hoàn tất).

        // Kiểm tra FileShare chỉ đọc cho nhân sự mới
        var grant = await context.ResourceGrants.SingleAsync(g => g.ResourceId == result.Value.HandoverFolderId);
        grant.PrincipalId.Should().Be(newUser.Id);
        grant.Role.Should().Be(ResourceRole.Viewer);
        context.FileShares.Should().BeEmpty();

        // Kiểm tra gửi email
        _emailServiceMock.Verify(s => s.SendUserActivationEmailAsync(
            "fresher_new@acme.com",
            newUser.FullName,
            It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_CrossDepartment_Colleague_ReturnsFailure()
    {
        // Arrange (EARS-19: Đồng nghiệp nhận bàn giao không thuộc cùng phòng ban)
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, otherDept, deptAdminRole, employeeRole) = SeedBaseData(context);

        var callerAdmin = new User(tenant.Id, dept.Id, "lead@acme.com", "Trưởng", "Phòng", "0901111111");
        context.Users.Add(callerAdmin);
        context.UserRoles.Add(new UserRole { UserId = callerAdmin.Id, RoleId = deptAdminRole.Id });

        _currentUserServiceMock.Setup(s => s.IsAuthenticated).Returns(true);
        _currentUserServiceMock.Setup(s => s.TenantId).Returns(tenant.Id);
        _currentUserServiceMock.Setup(s => s.UserId).Returns(callerAdmin.Id);

        var employee = new User(tenant.Id, dept.Id, "dev@acme.com", "Văn A", "Nguyễn", "0902222222");
        context.Users.Add(employee);
        context.UserRoles.Add(new UserRole { UserId = employee.Id, RoleId = employeeRole.Id });

        // Đồng nghiệp thuộc phòng Kinh Doanh (otherDept)
        var salesColleague = new User(tenant.Id, otherDept.Id, "sales@acme.com", "Thị C", "Lê", "0905555555");
        context.Users.Add(salesColleague);
        context.UserRoles.Add(new UserRole { UserId = salesColleague.Id, RoleId = employeeRole.Id });

        await context.SaveChangesAsync();

        var handler = CreateHandler(context);
        var command = new OffboardEmployeeCommand(
            TenantId: tenant.Id,
            EmployeeId: employee.Id,
            TargetUserId: salesColleague.Id
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("Đồng nghiệp tiếp nhận bàn giao phải thuộc cùng phòng ban với người nghỉ việc");
    }

    [Fact]
    public async Task Handle_DeptAdminCaller_OffboardsOtherDepartmentEmployee_ReturnsFailure()
    {
        // Arrange (EARS-17: Trưởng phòng cố tình offboard nhân viên phòng khác)
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, otherDept, deptAdminRole, employeeRole) = SeedBaseData(context);

        // Caller là Trưởng phòng Kỹ Thuật (dept)
        var callerAdmin = new User(tenant.Id, dept.Id, "lead_tech@acme.com", "Trưởng", "Tech", "0901111111");
        context.Users.Add(callerAdmin);
        context.UserRoles.Add(new UserRole { UserId = callerAdmin.Id, RoleId = deptAdminRole.Id });

        _currentUserServiceMock.Setup(s => s.IsAuthenticated).Returns(true);
        _currentUserServiceMock.Setup(s => s.TenantId).Returns(tenant.Id);
        _currentUserServiceMock.Setup(s => s.UserId).Returns(callerAdmin.Id);

        // Nhân viên thuộc phòng Kinh Doanh (otherDept)
        var salesEmp = new User(tenant.Id, otherDept.Id, "sales@acme.com", "Thị C", "Lê", "0905555555");
        context.Users.Add(salesEmp);
        context.UserRoles.Add(new UserRole { UserId = salesEmp.Id, RoleId = employeeRole.Id });

        await context.SaveChangesAsync();

        var handler = CreateHandler(context);
        var command = new OffboardEmployeeCommand(
            TenantId: tenant.Id,
            EmployeeId: salesEmp.Id,
            TargetUserId: callerAdmin.Id
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("Trưởng phòng chỉ có quyền vô hiệu hóa nhân viên thuộc phòng ban của mình");
    }

    [Fact]
    public async Task Handle_OffboardNonEmployee_WhenEmployeeIsDeptAdmin_ReturnsFailure()
    {
        // Arrange (EARS-18: Cố tình offboard tài khoản Trưởng phòng qua endpoint nhân viên)
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, _, deptAdminRole, _) = SeedBaseData(context);

        var callerAdmin = new User(tenant.Id, dept.Id, "lead@acme.com", "Trưởng", "Phòng", "0901111111");
        context.Users.Add(callerAdmin);
        context.UserRoles.Add(new UserRole { UserId = callerAdmin.Id, RoleId = deptAdminRole.Id });

        _currentUserServiceMock.Setup(s => s.IsAuthenticated).Returns(true);
        _currentUserServiceMock.Setup(s => s.TenantId).Returns(tenant.Id);
        _currentUserServiceMock.Setup(s => s.UserId).Returns(callerAdmin.Id);

        // Đối tượng bị offboard lại là một Trưởng phòng
        var anotherLead = new User(tenant.Id, dept.Id, "another_lead@acme.com", "Phó", "Phòng", "0906666666");
        context.Users.Add(anotherLead);
        context.UserRoles.Add(new UserRole { UserId = anotherLead.Id, RoleId = deptAdminRole.Id });

        await context.SaveChangesAsync();

        var handler = CreateHandler(context);
        var command = new OffboardEmployeeCommand(
            TenantId: tenant.Id,
            EmployeeId: anotherLead.Id,
            TargetUserId: callerAdmin.Id
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("Tài khoản chỉ định không phải là Nhân viên (Employee). Vui lòng sử dụng chức năng bàn giao Trưởng phòng tương ứng");
    }

    [Fact]
    public async Task Handle_TargetUserInactive_ReturnsFailure()
    {
        // Arrange (EARS-21: Người nhận bị vô hiệu hóa)
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, _, deptAdminRole, employeeRole) = SeedBaseData(context);

        var callerAdmin = new User(tenant.Id, dept.Id, "lead@acme.com", "Trưởng", "Phòng", "0901111111");
        context.Users.Add(callerAdmin);
        context.UserRoles.Add(new UserRole { UserId = callerAdmin.Id, RoleId = deptAdminRole.Id });

        _currentUserServiceMock.Setup(s => s.IsAuthenticated).Returns(true);
        _currentUserServiceMock.Setup(s => s.TenantId).Returns(tenant.Id);
        _currentUserServiceMock.Setup(s => s.UserId).Returns(callerAdmin.Id);

        var employee = new User(tenant.Id, dept.Id, "dev@acme.com", "Văn A", "Nguyễn", "0902222222");
        context.Users.Add(employee);
        context.UserRoles.Add(new UserRole { UserId = employee.Id, RoleId = employeeRole.Id });

        var inactiveColleague = new User(tenant.Id, dept.Id, "inactive@acme.com", "Văn D", "Hoàng", "0907777777")
        {
            IsActive = false
        };
        context.Users.Add(inactiveColleague);
        context.UserRoles.Add(new UserRole { UserId = inactiveColleague.Id, RoleId = employeeRole.Id });

        await context.SaveChangesAsync();

        var handler = CreateHandler(context);
        var command = new OffboardEmployeeCommand(
            TenantId: tenant.Id,
            EmployeeId: employee.Id,
            TargetUserId: inactiveColleague.Id
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("Người tiếp nhận bàn giao không tồn tại hoặc đang bị vô hiệu hóa");
    }

    [Fact]
    public async Task Handle_NewEmployeeEmailAlreadyExists_ReturnsFailure()
    {
        // Arrange (EARS-23: Email nhân viên mới đã tồn tại)
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, _, deptAdminRole, employeeRole) = SeedBaseData(context);

        var callerAdmin = new User(tenant.Id, dept.Id, "lead@acme.com", "Trưởng", "Phòng", "0901111111");
        context.Users.Add(callerAdmin);
        context.UserRoles.Add(new UserRole { UserId = callerAdmin.Id, RoleId = deptAdminRole.Id });

        _currentUserServiceMock.Setup(s => s.IsAuthenticated).Returns(true);
        _currentUserServiceMock.Setup(s => s.TenantId).Returns(tenant.Id);
        _currentUserServiceMock.Setup(s => s.UserId).Returns(callerAdmin.Id);

        var employee = new User(tenant.Id, dept.Id, "dev@acme.com", "Văn A", "Nguyễn", "0902222222");
        context.Users.Add(employee);
        context.UserRoles.Add(new UserRole { UserId = employee.Id, RoleId = employeeRole.Id });

        var existingUser = new User(tenant.Id, dept.Id, "existing_email@acme.com", "Người", "Cũ", "0908888888");
        context.Users.Add(existingUser);
        await context.SaveChangesAsync();

        var handler = CreateHandler(context);
        var command = new OffboardEmployeeCommand(
            TenantId: tenant.Id,
            EmployeeId: employee.Id,
            NewEmployeeEmail: "existing_email@acme.com",
            NewEmployeeFirstName: "Mới",
            NewEmployeeLastName: "Người"
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("đã tồn tại trong hệ thống");
    }

    // -------------------------------------------------------------------------
    //  Nhân viên nghỉ việc: TOÀN BỘ file trong Drive cá nhân phải lên Kho chung
    // -------------------------------------------------------------------------

    private sealed record NestedDriveSeed(
        Tenant Tenant, Department Dept, User Employee, User Colleague,
        Folder RootFolder, Folder SubFolder,
        FileEntry FileInRoot, FileEntry FileInSub, FileEntry LooseFile, FileEntry ColleagueOwnFile);

    // Drive cá nhân: HopDong/ → 2026/ → BaoCaoQ1.xlsx ; HopDong/HD01.pdf ; GhiChu.txt (gốc)
    private NestedDriveSeed SeedEmployeeWithNestedDrive(Infrastructure.Persistence.AppDbContext context)
    {
        var (tenant, dept, _, deptAdminRole, employeeRole) = SeedBaseData(context);

        var callerAdmin = new User(tenant.Id, dept.Id, "lead@acme.com", "Trưởng", "Phòng", null);
        context.Users.Add(callerAdmin);
        context.UserRoles.Add(new UserRole { UserId = callerAdmin.Id, RoleId = deptAdminRole.Id });

        var employee = new User(tenant.Id, dept.Id, "leaver@acme.com", "Văn A", "Nguyễn", null);
        context.Users.Add(employee);
        context.UserRoles.Add(new UserRole { UserId = employee.Id, RoleId = employeeRole.Id });

        var colleague = new User(tenant.Id, dept.Id, "colleague@acme.com", "Văn B", "Trần", null);
        context.Users.Add(colleague);
        context.UserRoles.Add(new UserRole { UserId = colleague.Id, RoleId = employeeRole.Id });

        Folder PersonalFolder(string name, Guid? parentId) => new()
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, OwnerId = employee.Id,
            DriveKind = DriveKind.Personal, DriveOwnerId = employee.Id, Name = name, ParentFolderId = parentId
        };
        FileEntry PersonalFile(Guid ownerId, string name, Guid? folderId) => new()
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, OwningDepartmentId = dept.Id,
            OwnerId = ownerId, DriveKind = DriveKind.Personal, DriveOwnerId = ownerId,
            FolderId = folderId, Name = name, SizeBytes = 1000, StorageKey = $"key-{Guid.NewGuid():N}"
        };

        var rootFolder = PersonalFolder("HopDong", null);
        var subFolder = PersonalFolder("2026", rootFolder.Id);
        context.Folders.AddRange(rootFolder, subFolder);

        var fileInRoot = PersonalFile(employee.Id, "HD01.pdf", rootFolder.Id);
        var fileInSub = PersonalFile(employee.Id, "BaoCaoQ1.xlsx", subFolder.Id);
        var looseFile = PersonalFile(employee.Id, "GhiChu.txt", null);
        var colleagueOwnFile = PersonalFile(colleague.Id, "CuaDongNghiep.docx", null);
        context.FileEntries.AddRange(fileInRoot, fileInSub, looseFile, colleagueOwnFile);

        context.SaveChanges();

        _currentUserServiceMock.Setup(s => s.IsAuthenticated).Returns(true);
        _currentUserServiceMock.Setup(s => s.TenantId).Returns(tenant.Id);
        _currentUserServiceMock.Setup(s => s.UserId).Returns(callerAdmin.Id);

        return new NestedDriveSeed(tenant, dept, employee, colleague, rootFolder, subFolder,
            fileInRoot, fileInSub, looseFile, colleagueOwnFile);
    }

    [Fact]
    public async Task Offboard_MovesEveryPersonalFile_IncludingNestedAndRootLevel_ToDepartmentShared()
    {
        using var context = TestDbContextFactory.Create();
        var s = SeedEmployeeWithNestedDrive(context);

        var result = await CreateHandler(context).Handle(
            new OffboardEmployeeCommand(TenantId: s.Tenant.Id, EmployeeId: s.Employee.Id, TargetUserId: s.Colleague.Id),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.Error);
        result.Value!.TransferredFilesCount.Should().Be(3);
        result.Value.TransferredFoldersCount.Should().Be(2);

        // Không còn file/folder nào nằm trong Drive cá nhân của người nghỉ việc
        (await context.FileEntries.CountAsync(f => f.DriveKind == DriveKind.Personal && f.DriveOwnerId == s.Employee.Id))
            .Should().Be(0);
        (await context.Folders.CountAsync(f => f.DriveKind == DriveKind.Personal && f.DriveOwnerId == s.Employee.Id))
            .Should().Be(0);

        foreach (var fileId in new[] { s.FileInRoot.Id, s.FileInSub.Id, s.LooseFile.Id })
        {
            var file = await context.FileEntries.FindAsync(fileId);
            file!.DriveKind.Should().Be(DriveKind.DepartmentShared);
            file.DriveOwnerId.Should().Be(s.Dept.Id);
            file.OwningDepartmentId.Should().Be(s.Dept.Id);
        }

        // Cấu trúc cây được giữ nguyên, treo dưới folder bàn giao trong Kho chung
        var handoverId = result.Value.HandoverFolderId;
        (await context.Folders.FindAsync(s.RootFolder.Id))!.ParentFolderId.Should().Be(handoverId);
        (await context.Folders.FindAsync(s.SubFolder.Id))!.ParentFolderId.Should().Be(s.RootFolder.Id);
        (await context.FileEntries.FindAsync(s.FileInSub.Id))!.FolderId.Should().Be(s.SubFolder.Id);
        (await context.FileEntries.FindAsync(s.FileInRoot.Id))!.FolderId.Should().Be(s.RootFolder.Id);
        (await context.FileEntries.FindAsync(s.LooseFile.Id))!.FolderId.Should().Be(handoverId);
    }

    [Fact]
    public async Task Offboard_GrantsReceiverViewer_OnHandoverFolder()
    {
        using var context = TestDbContextFactory.Create();
        var s = SeedEmployeeWithNestedDrive(context);

        var result = await CreateHandler(context).Handle(
            new OffboardEmployeeCommand(TenantId: s.Tenant.Id, EmployeeId: s.Employee.Id, TargetUserId: s.Colleague.Id),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.Error);

        var grant = await context.ResourceGrants.SingleAsync();
        grant.ResourceId.Should().Be(result.Value!.HandoverFolderId);
        grant.ResourceKind.Should().Be(ResourceKind.Folder);
        grant.PrincipalId.Should().Be(s.Colleague.Id);
        grant.PrincipalKind.Should().Be(PrincipalKind.User);
        grant.Role.Should().Be(ResourceRole.Viewer);
        grant.ExpiresAt.Should().BeNull();
        context.FileShares.Should().BeEmpty();
    }

    [Fact]
    public async Task Offboard_DoesNotMoveReceiversOwnPersonalFiles()
    {
        using var context = TestDbContextFactory.Create();
        var s = SeedEmployeeWithNestedDrive(context);

        var result = await CreateHandler(context).Handle(
            new OffboardEmployeeCommand(TenantId: s.Tenant.Id, EmployeeId: s.Employee.Id, TargetUserId: s.Colleague.Id),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.Error);
        var colleagueFile = await context.FileEntries.FindAsync(s.ColleagueOwnFile.Id);
        colleagueFile!.DriveKind.Should().Be(DriveKind.Personal);
        colleagueFile.DriveOwnerId.Should().Be(s.Colleague.Id);
    }

    [Fact]
    public async Task OffboardEmployee_LinkedFile_EndsInDepartmentShared_NotInHandoverFolder()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, _, deptAdminRole, employeeRole) = SeedBaseData(context);

        var callerAdmin = new User(tenant.Id, dept.Id, "lead@acme.com", "Trưởng", "Phòng", null);
        context.Users.Add(callerAdmin);
        context.UserRoles.Add(new UserRole { UserId = callerAdmin.Id, RoleId = deptAdminRole.Id });

        _currentUserServiceMock.Setup(s => s.IsAuthenticated).Returns(true);
        _currentUserServiceMock.Setup(s => s.TenantId).Returns(tenant.Id);
        _currentUserServiceMock.Setup(s => s.UserId).Returns(callerAdmin.Id);

        var employee = new User(tenant.Id, dept.Id, "emp@acme.com", "Emp", "One", null);
        context.Users.Add(employee);
        context.UserRoles.Add(new UserRole { UserId = employee.Id, RoleId = employeeRole.Id });

        var colleague = new User(tenant.Id, dept.Id, "col@acme.com", "Col", "Two", null);
        context.Users.Add(colleague);
        context.UserRoles.Add(new UserRole { UserId = colleague.Id, RoleId = employeeRole.Id });

        // A linked personal file
        var linkedFile = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            OwningDepartmentId = dept.Id,
            OwnerId = employee.Id,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = employee.Id,
            Name = "shared-report.pdf",
            SizeBytes = 5_000_000L,
            StorageKey = $"key-{Guid.NewGuid():N}"
        };
        context.FileEntries.Add(linkedFile);

        var targetFolderId = Guid.NewGuid();
        var link = new DepartmentSharedLink
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            FileEntryId = linkedFile.Id,
            TargetFolderId = targetFolderId,
            SharedByUserId = employee.Id
        };
        context.DepartmentSharedLinks.Add(link);
        await context.SaveChangesAsync(default);

        _quotaAllocationServiceMock
            .Setup(q => q.MoveFileQuotaAsync(
                QuotaOwnerKind.User, employee.Id,
                QuotaOwnerKind.DepartmentShared, dept.Id,
                It.IsAny<IReadOnlyCollection<Guid>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(5_000_000L);

        var materializerMock = new Mock<CleanArchCqrs.Application.Features.Drive.Services.IDepartmentSharedLinkMaterializer>();
        var materializerSvc = new DepartmentSharedLinkMaterializer(context, _quotaAllocationServiceMock.Object);

        var handler = new OffboardEmployeeCommandHandler(
            context,
            _currentUserServiceMock.Object,
            _emailServiceMock.Object,
            _quotaAllocationServiceMock.Object,
            _physicalMoveServiceMock.Object,
            _storageServiceFactoryMock.Object,
            new Infrastructure.Services.DataHandoverEngine(context, Microsoft.Extensions.Logging.Abstractions.NullLogger<Infrastructure.Services.DataHandoverEngine>.Instance),
            lockMonitor: Moq.Mock.Of<CleanArchCqrs.Application.Features.Quota.Locking.IQuotaLockMonitor>(),
            departmentAuthority: Moq.Mock.Of<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>(),
            materializer: materializerSvc,
            logger: _loggerMock.Object);

        // Act
        var result = await handler.Handle(
            new OffboardEmployeeCommand(TenantId: tenant.Id, EmployeeId: employee.Id, TargetUserId: colleague.Id),
            CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue(result.Error);

        var fileDb = await context.FileEntries.FindAsync(linkedFile.Id);
        fileDb!.DriveKind.Should().Be(DriveKind.DepartmentShared,
            "linked file should be materialized into Kho chung, not remain Personal");
        fileDb.DriveOwnerId.Should().Be(dept.Id);
        fileDb.FolderId.Should().Be(targetFolderId);

        // The link must be removed after materialization
        context.DepartmentSharedLinks.Local.Should().NotContain(l => l.Id == link.Id);

        // The file should NOT be in the handover folder (it went to dept shared directly)
        fileDb.FolderId.Should().NotBe(result.Value!.HandoverFolderId);
    }
}

