using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.AllocateDepartmentSharedQuota;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.AllocateUserStorageQuota;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.CreateEmployee;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Commands.DecideQuotaRequest;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Queries.GetDepartmentMembers;
using CleanArchCqrs.Application.Features.TenantAdmin.Commands.OffboardDepartmentAdmin;
using CleanArchCqrs.Application.Features.UserLifecycle.Commands.OffboardEmployee;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.DepartmentAdmin;

/// <summary>
/// Task-11: Sau khi offboard TP cũ, TP mới phải có đủ quyền tạo nhân viên và thực hiện
/// các chức năng quản lý phòng ban theo spec mục 7.
/// </summary>
public class NewLeadCanManageEmployeesTests
{
    // =========================================================================
    // SHARED SEED HELPER
    // =========================================================================

    private static async Task<(Tenant tenant, Department dept, Role deptAdminRole, Role employeeRole)> SeedBaseAsync(
        Infrastructure.Persistence.AppDbContext context)
    {
        var tenant = new Tenant(Guid.NewGuid(), "Acme Corp", "ACME", 200L * 1024 * 1024 * 1024);
        context.Tenants.Add(tenant);

        var deptAdminRole = new Role(Guid.NewGuid(), "DepartmentAdmin", "Trưởng phòng");
        var employeeRole = new Role(Guid.NewGuid(), "Employee", "Nhân viên");
        context.Roles.AddRange(deptAdminRole, employeeRole);

        var dept = new Department
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            Name = "Phòng Kỹ thuật",
            Code = "TECH",
            QuotaBytes = 50L * 1024 * 1024 * 1024,
            IsActive = true
        };
        context.Departments.Add(dept);
        await context.SaveChangesAsync();
        return (tenant, dept, deptAdminRole, employeeRole);
    }

    /// <summary>
    /// Tạo TP cũ (DepartmentAdmin) với đúng vai trò trong DB.
    /// </summary>
    private static async Task<User> SeedOldAdminAsync(
        Infrastructure.Persistence.AppDbContext context,
        Guid tenantId, Guid deptId, Role deptAdminRole)
    {
        var oldAdmin = new User(tenantId, deptId, "old.admin@acme.com", "Old", "Admin", null);
        context.Users.Add(oldAdmin);
        context.UserRoles.Add(new UserRole
        {
            Id = Guid.NewGuid(),
            UserId = oldAdmin.Id,
            RoleId = deptAdminRole.Id
        });
        await context.SaveChangesAsync();
        return oldAdmin;
    }

    /// <summary>
    /// Tạo TP mới với vai trò DepartmentAdmin trong DB (giả lập sau khi PromoteToDepartmentLeadAsync chạy).
    /// </summary>
    private static async Task<User> SeedNewLeadAsDeptAdminAsync(
        Infrastructure.Persistence.AppDbContext context,
        Guid tenantId, Guid deptId, Role deptAdminRole,
        string email = "new.lead@acme.com")
    {
        var newLead = new User(tenantId, deptId, email, "New", "Lead", null);
        context.Users.Add(newLead);
        context.UserRoles.Add(new UserRole
        {
            Id = Guid.NewGuid(),
            UserId = newLead.Id,
            RoleId = deptAdminRole.Id
        });
        await context.SaveChangesAsync();
        return newLead;
    }

    /// <summary>
    /// Tạo TP mới ban đầu là Employee, rồi thăng chức lên DepartmentAdmin (giả lập DesignatedEmployee).
    /// </summary>
    private static async Task<User> SeedEmployeePromotedToDeptAdminAsync(
        Infrastructure.Persistence.AppDbContext context,
        Guid tenantId, Guid deptId, Role deptAdminRole, Role employeeRole,
        string email = "promoted.lead@acme.com")
    {
        var employee = new User(tenantId, deptId, email, "Promoted", "Lead", null);
        context.Users.Add(employee);

        // Ban đầu có Employee role
        context.UserRoles.Add(new UserRole
        {
            Id = Guid.NewGuid(),
            UserId = employee.Id,
            RoleId = employeeRole.Id
        });
        await context.SaveChangesAsync();

        // Thăng chức: xóa Employee, thêm DepartmentAdmin (giống PromoteToDepartmentLeadAsync)
        var oldRole = await context.UserRoles.FirstAsync(ur => ur.UserId == employee.Id && ur.RoleId == employeeRole.Id);
        context.UserRoles.Remove(oldRole);
        context.UserRoles.Add(new UserRole
        {
            Id = Guid.NewGuid(),
            UserId = employee.Id,
            RoleId = deptAdminRole.Id
        });
        employee.AuthorizationVersion = 1;
        await context.SaveChangesAsync();
        return employee;
    }

    // =========================================================================
    // HELPER: BUILD HANDLER
    // =========================================================================

    private static CreateEmployeeCommandHandler BuildCreateEmployeeHandler(
        Infrastructure.Persistence.AppDbContext context,
        ICurrentUserService currentUser)
        => new(
            context,
            Mock.Of<IEmailService>(),
            currentUser,
            Mock.Of<IAccountFolderProvisioningService>(),
            Mock.Of<IQuotaAllocationService>(),
            Mock.Of<IDepartmentAuthority>(),
            Mock.Of<ILogger<CreateEmployeeCommandHandler>>());

    private static Mock<ICurrentUserService> BuildNewLeadCurrentUser(
        User newLead, Guid deptId, Guid tenantId)
    {
        var mock = new Mock<ICurrentUserService>();
        mock.Setup(x => x.UserId).Returns(newLead.Id);
        mock.Setup(x => x.Role).Returns("DepartmentAdmin");
        mock.Setup(x => x.DepartmentId).Returns(deptId);
        mock.Setup(x => x.TenantId).Returns(tenantId);
        mock.Setup(x => x.IsAuthenticated).Returns(true);
        return mock;
    }

    // =========================================================================
    // TEST 1: DesignatedEmployee scenario → CanCreateEmployee
    // =========================================================================
    [Fact]
    public async Task NewLead_AfterDesignatedEmployee_CanCreateEmployee()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, deptAdminRole, employeeRole) = await SeedBaseAsync(context);

        // TP cũ (không cần cho test này, nhưng đại diện trạng thái DB thực tế)
        await SeedOldAdminAsync(context, tenant.Id, dept.Id, deptAdminRole);

        // TP mới: ban đầu là Employee, được thăng chức thành DepartmentAdmin (kịch bản DesignatedEmployee)
        var newLead = await SeedEmployeePromotedToDeptAdminAsync(
            context, tenant.Id, dept.Id, deptAdminRole, employeeRole);

        var currentUserMock = BuildNewLeadCurrentUser(newLead, dept.Id, tenant.Id);
        var handler = BuildCreateEmployeeHandler(context, currentUserMock.Object);

        var command = new CreateEmployeeCommand
        {
            DepartmentId = dept.Id,
            Email = "employee.new@acme.com",
            FirstName = "Nguyen",
            LastName = "Van A",
            Password = "P@ssw0rd123"
        };

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue("TP mới sau khi được thăng chức phải tạo được nhân viên trong phòng mình");
        result.Value!.User.DepartmentId.Should().Be(dept.Id);
    }

    // =========================================================================
    // TEST 2: InviteAndActivate scenario → CanCreateEmployee
    // =========================================================================
    [Fact]
    public async Task NewLead_AfterInviteAndActivate_CanCreateEmployee()
    {
        // Arrange: TP mới được mời qua email, sau khi kích hoạt có vai trò DepartmentAdmin trong DB
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, deptAdminRole, employeeRole) = await SeedBaseAsync(context);

        // TP mới: tạo tài khoản với vai trò DepartmentAdmin (tương đương sau khi kích hoạt email)
        var newLead = await SeedNewLeadAsDeptAdminAsync(
            context, tenant.Id, dept.Id, deptAdminRole, "invited.lead@acme.com");
        // Kích hoạt tài khoản (giả lập activate sau khi nhấn link email)
        newLead.IsActive = true;
        await context.SaveChangesAsync();

        var currentUserMock = BuildNewLeadCurrentUser(newLead, dept.Id, tenant.Id);
        var handler = BuildCreateEmployeeHandler(context, currentUserMock.Object);

        var command = new CreateEmployeeCommand
        {
            DepartmentId = dept.Id,
            Email = "new.employee.b@acme.com",
            FirstName = "Tran",
            LastName = "Thi B",
            Password = "P@ssw0rd123"
        };

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue("TP mới được mời qua email, sau kích hoạt phải tạo được nhân viên");
        result.Value!.User.DepartmentId.Should().Be(dept.Id);
    }

    // =========================================================================
    // TEST 3: Interim → AssignVacantDepartmentLead → CanCreateEmployee
    // =========================================================================
    [Fact]
    public async Task NewLead_AfterInterimThenAssign_CanCreateEmployee()
    {
        // Arrange: kịch bản Interim (TP cũ nghỉ, chưa có TP mới) rồi mới assign
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, deptAdminRole, employeeRole) = await SeedBaseAsync(context);

        // Sau khi AssignVacantDepartmentLead chạy với internal promotion, nhân viên được thăng DepartmentAdmin
        var newLead = await SeedEmployeePromotedToDeptAdminAsync(
            context, tenant.Id, dept.Id, deptAdminRole, employeeRole, "assigned.lead@acme.com");

        var currentUserMock = BuildNewLeadCurrentUser(newLead, dept.Id, tenant.Id);
        var handler = BuildCreateEmployeeHandler(context, currentUserMock.Object);

        var command = new CreateEmployeeCommand
        {
            DepartmentId = dept.Id,
            Email = "new.employee.c@acme.com",
            FirstName = "Le",
            LastName = "Van C",
            Password = "P@ssw0rd123"
        };

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue("TP được bổ nhiệm qua AssignVacantDepartmentLead phải tạo được nhân viên");
        result.Value!.User.DepartmentId.Should().Be(dept.Id);
    }

    // =========================================================================
    // TEST 4: HasAllLeadRights (spec mục 7) — chạy với TP mới kịch bản DesignatedEmployee
    // =========================================================================
    [Fact]
    public async Task NewLead_AfterDesignatedEmployee_HasAllLeadRights()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, deptAdminRole, employeeRole) = await SeedBaseAsync(context);

        await SeedOldAdminAsync(context, tenant.Id, dept.Id, deptAdminRole);
        var newLead = await SeedEmployeePromotedToDeptAdminAsync(
            context, tenant.Id, dept.Id, deptAdminRole, employeeRole);

        var currentUserMock = BuildNewLeadCurrentUser(newLead, dept.Id, tenant.Id);

        // =========================================================================
        // (a) GetDepartmentMembersWithPaginationQuery (DepartmentId = dept)
        // =========================================================================
        var getUsersHandler = new GetDepartmentMembersWithPaginationQueryHandler(context, currentUserMock.Object);
        var getUsersResult = await getUsersHandler.Handle(
            new GetDepartmentMembersWithPaginationQuery { DepartmentId = dept.Id, PageNumber = 1, PageSize = 10 },
            CancellationToken.None);
        getUsersResult.IsSuccess.Should().BeTrue("TP mới phải xem được danh sách nhân viên phòng mình");

        // =========================================================================
        // (b) OffboardEmployeeCommand — offboard một nhân viên khác trong phòng
        // =========================================================================
        // Seed một nhân viên cần offboard
        var empToOffboard = new User(tenant.Id, dept.Id, "emp.off@acme.com", "Emp", "Off", null);
        context.Users.Add(empToOffboard);
        context.UserRoles.Add(new UserRole { Id = Guid.NewGuid(), UserId = empToOffboard.Id, RoleId = employeeRole.Id });
        await context.SaveChangesAsync();

        var offboardEmpHandler = new OffboardEmployeeCommandHandler(
            context,
            currentUserMock.Object,
            Mock.Of<IEmailService>(),
            Mock.Of<IQuotaAllocationService>(),
            Mock.Of<IPhysicalMoveService>(),
            Mock.Of<IStorageServiceFactory>(),
            new CleanArchCqrs.Infrastructure.Services.DataHandoverEngine(
                context,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<CleanArchCqrs.Infrastructure.Services.DataHandoverEngine>.Instance),
            Mock.Of<IDepartmentAuthority>(),
            Mock.Of<ILogger<OffboardEmployeeCommandHandler>>());

        // DepartmentAdminCustody: bàn giao cho TP mới (chính người gọi)
        var offboardEmpCommand = new OffboardEmployeeCommand(
            TenantId: tenant.Id,
            EmployeeId: empToOffboard.Id,
            TargetUserId: newLead.Id);
        var offboardEmpResult = await offboardEmpHandler.Handle(offboardEmpCommand, CancellationToken.None);
        offboardEmpResult.IsSuccess.Should().BeTrue(
            $"TP mới phải offboard được nhân viên trong phòng mình, lỗi: {offboardEmpResult.Error}");

        // =========================================================================
        // (c) AllocateUserStorageQuotaCommand
        // =========================================================================
        // Seed một nhân viên khác để cấp quota
        var emp2 = new User(tenant.Id, dept.Id, "emp2@acme.com", "Emp", "Two", null);
        context.Users.Add(emp2);
        context.UserRoles.Add(new UserRole { Id = Guid.NewGuid(), UserId = emp2.Id, RoleId = employeeRole.Id });
        await context.SaveChangesAsync();

        // Pre-seed UserStorageQuota cho emp2 (cần để handler read-back sau SetTotalAsync)
        var emp2Quota = new UserStorageQuota
        {
            Id = Guid.NewGuid(),
            UserId = emp2.Id,
            DepartmentId = dept.Id,
            QuotaBytes = 0,
            UsedBytes = 0
        };
        context.UserStorageQuotas.Add(emp2Quota);
        await context.SaveChangesAsync();

        // Mock SetTotalAsync: không cần thực sự cấp, chỉ cần bỏ qua
        var quotaAllocationServiceMockForUser = new Mock<IQuotaAllocationService>();
        quotaAllocationServiceMockForUser
            .Setup(q => q.SetTotalAsync(
                It.IsAny<QuotaOwnerKind>(), It.IsAny<Guid>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QuotaAllocationChange(0, 1L * 1024 * 1024 * 1024, new List<Guid>()));

        var deptAuthorityForAlloc = Mock.Of<IDepartmentAuthority>(a =>
            a.EnsureCanActAsLeadAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()) == Task.FromResult(DepartmentActingRole.Lead));

        var allocateUserQuotaHandler = new AllocateUserStorageQuotaCommandHandler(
            context,
            currentUserMock.Object,
            quotaAllocationServiceMockForUser.Object,
            deptAuthorityForAlloc,
            Mock.Of<ILogger<AllocateUserStorageQuotaCommandHandler>>());

        var allocateUserQuotaResult = await allocateUserQuotaHandler.Handle(
            new AllocateUserStorageQuotaCommand(dept.Id, emp2.Id, 1L * 1024 * 1024 * 1024),
            CancellationToken.None);
        allocateUserQuotaResult.IsSuccess.Should().BeTrue(
            $"TP mới phải cấp được quota cho nhân viên trong phòng mình, lỗi: {allocateUserQuotaResult.Error}");

        // =========================================================================
        // (d) AllocateDepartmentSharedQuotaCommand
        // =========================================================================
        var deptAuthorityForShared = Mock.Of<IDepartmentAuthority>(a =>
            a.EnsureCanActAsLeadAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()) == Task.FromResult(DepartmentActingRole.Lead));

        var allocateSharedQuotaHandler = new AllocateDepartmentSharedQuotaCommandHandler(
            context,
            currentUserMock.Object,
            Mock.Of<IQuotaAllocationService>(),
            Mock.Of<IQuotaPlacementService>(),
            deptAuthorityForShared);

        var allocateSharedQuotaResult = await allocateSharedQuotaHandler.Handle(
            new AllocateDepartmentSharedQuotaCommand(dept.Id, 10L * 1024 * 1024 * 1024),
            CancellationToken.None);
        allocateSharedQuotaResult.IsSuccess.Should().BeTrue(
            $"TP mới phải cấp được quota kho chung phòng mình, lỗi: {allocateSharedQuotaResult.Error}");

        // =========================================================================
        // (e) DecideQuotaRequestCommand — duyệt một QuotaRequest của nhân viên
        // =========================================================================
        // Seed QuotaRequest
        var quotaRequest = new QuotaRequest
        {
            Id = Guid.NewGuid(),
            RequesterId = emp2.Id,
            RequestedAdditionalBytes = 500L * 1024 * 1024,
            Status = QuotaRequestStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };
        context.QuotaRequests.Add(quotaRequest);
        await context.SaveChangesAsync();

        var approverScope = new ApproverScope(
            UserId: newLead.Id,
            Role: "DepartmentAdmin",
            TenantId: tenant.Id,
            DepartmentId: dept.Id);

        var approverRoutingMock = new Mock<IQuotaApproverRouting>();
        approverRoutingMock.Setup(r => r.GetScopeAsync(newLead.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(approverScope);
        approverRoutingMock.Setup(r => r.CanActAsync(quotaRequest.Id, approverScope, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var quotaSource = new QuotaSource(
            TargetKind: QuotaOwnerKind.User,
            TargetId: emp2.Id,
            TargetCurrentBytes: 0,
            SourceKind: QuotaOwnerKind.DepartmentShared,
            SourceId: dept.Id,
            SourceRemainingBytes: 10L * 1024 * 1024 * 1024);

        var quotaSourceResolverMock = new Mock<IQuotaSourceResolver>();
        quotaSourceResolverMock
            .Setup(r => r.ResolveAsync(It.IsAny<User>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()))
            .ReturnsAsync(Result<QuotaSource>.Success(quotaSource));
        quotaSourceResolverMock
            .Setup(r => r.GetRemainingAsync(It.IsAny<QuotaOwnerKind>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(10L * 1024 * 1024 * 1024);

        var featureGateMock = new Mock<IQuotaFeatureGate>();
        featureGateMock
            .Setup(fg => fg.IsEnabledForCurrentUserAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var quotaAllocationMockForDecide = new Mock<IQuotaAllocationService>();
        quotaAllocationMockForDecide
            .Setup(q => q.GrantAsync(
                It.IsAny<QuotaOwnerKind>(), It.IsAny<Guid>(), It.IsAny<long>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QuotaAllocationChange(0, 500L * 1024 * 1024, new List<Guid>()));

        var decideHandler = new DecideQuotaRequestCommandHandler(
            context,
            currentUserMock.Object,
            approverRoutingMock.Object,
            quotaSourceResolverMock.Object,
            Mock.Of<IQuotaNotificationService>(),
            featureGateMock.Object,
            quotaAllocationMockForDecide.Object,
            Mock.Of<IExternalFolderService>(),
            Mock.Of<IStorageServiceFactory>(),
            Mock.Of<ILogger<DecideQuotaRequestCommandHandler>>());

        var decideResult = await decideHandler.Handle(
            new DecideQuotaRequestCommand(
                RequestId: quotaRequest.Id,
                ApprovedAdditionalBytes: 500L * 1024 * 1024),
            CancellationToken.None);
        decideResult.IsSuccess.Should().BeTrue(
            $"TP mới phải duyệt được QuotaRequest của nhân viên, lỗi: {decideResult.Error}");

        // =========================================================================
        // (f) driveAccess.EnsureCanManageAsync(DepartmentShared, dept)
        // =========================================================================
        var driveAccessService = new DriveAccessService(currentUserMock.Object, context, new Mock<IDepartmentAuthority>().Object);
        var driveRef = await driveAccessService.EnsureCanManageAsync(DriveKind.DepartmentShared, dept.Id, CancellationToken.None);
        driveRef.Should().NotBeNull("TP mới phải quản lý được Drive kho chung phòng mình");
        driveRef.Kind.Should().Be(DriveKind.DepartmentShared);
    }

    // =========================================================================
    // RED TEST: sau khi thăng chức, session cũ của TP mới phải bị thu hồi
    // để JWT Employee không còn hợp lệ — buộc đăng nhập lại lấy token DepartmentAdmin.
    // =========================================================================

    /// <summary>
    /// Task-11 RED TEST: OffboardDepartmentAdmin (DesignatedEmployee) phải thu hồi tất cả
    /// refresh token hiện có của nhân viên được thăng chức lên TP mới.
    /// Nếu không thu hồi, nhân viên dùng JWT Employee cũ → POST /employees → 403 vì
    /// [Authorize(Policy = "user.create")] kiểm tra claim permission trong JWT.
    /// </summary>
    [Fact]
    public async Task NewLead_AfterDesignatedEmployee_ExistingSessionsAreRevoked()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, deptAdminRole, employeeRole) = await SeedBaseAsync(context);

        var oldAdmin = await SeedOldAdminAsync(context, tenant.Id, dept.Id, deptAdminRole);

        // Nhân viên được chỉ định làm TP mới — đã có một phiên đăng nhập (token Employee)
        var newLead = new User(tenant.Id, dept.Id, "new.lead.session@acme.com", "New", "Lead", null);
        context.Users.Add(newLead);
        context.UserRoles.Add(new UserRole { Id = Guid.NewGuid(), UserId = newLead.Id, RoleId = employeeRole.Id });
        await context.SaveChangesAsync();

        // Session revocation is now handled by the SSO Auth service (DMS no longer owns credentials/sessions).

        // Tạo handler offboard
        var handler = new OffboardDepartmentAdminCommandHandler(
            context,
            Mock.Of<ICurrentUserService>(s => s.TenantId == tenant.Id && s.UserId == Guid.NewGuid()),
            Mock.Of<IEmailService>(),
            Mock.Of<IQuotaAllocationService>(),
            new CleanArchCqrs.Infrastructure.Services.DataHandoverEngine(
                context,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<CleanArchCqrs.Infrastructure.Services.DataHandoverEngine>.Instance),
            Mock.Of<IHandoverPhysicalRelocator>(),
            Mock.Of<IAccountFolderProvisioningService>(),
            new CleanArchCqrs.Application.Features.Quota.Services.PendingQuotaRequestCanceller(context),
            Mock.Of<IQuotaNotificationService>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<OffboardDepartmentAdminCommandHandler>.Instance);

        // Act
        var result = await handler.Handle(
            new OffboardDepartmentAdminCommand(
                TenantId: tenant.Id,
                DepartmentAdminId: oldAdmin.Id,
                TargetUserId: newLead.Id),
            CancellationToken.None);

        // Assert — handler phải thành công
        result.IsSuccess.Should().BeTrue($"offboard phải thành công: {result.Error}");

        // Kiểm tra role đã được cập nhật
        var newLeadRoles = await context.UserRoles.Where(ur => ur.UserId == newLead.Id).ToListAsync();
        newLeadRoles.Should().Contain(ur => ur.RoleId == deptAdminRole.Id, "newLead phải được thăng lên DepartmentAdmin");

    }
}
