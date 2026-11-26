using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.TenantAdmin.Commands.OffboardDepartmentAdmin;
using Microsoft.Extensions.Logging.Abstractions;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.TenantAdmin;

public class OffboardDepartmentAdminCommandHandlerTests
{
    private readonly Mock<ICurrentUserService> _currentUserServiceMock = new();
    private readonly Mock<IPasswordHasher> _passwordHasherMock = new();
    private readonly Mock<IEmailService> _emailServiceMock = new();
    private readonly Mock<IQuotaAllocationService> _quotaAllocationServiceMock = new();
    private readonly Mock<CleanArchCqrs.Application.Features.Drive.Services.IHandoverPhysicalRelocator> _physicalRelocatorMock = new();
    private readonly Mock<CleanArchCqrs.Application.Features.Quota.Services.IAccountFolderProvisioningService> _folderProvisioningMock = new();
    private readonly Mock<ILogger<OffboardDepartmentAdminCommandHandler>> _loggerMock = new();

    private OffboardDepartmentAdminCommandHandler CreateHandler(Infrastructure.Persistence.AppDbContext context) =>
        new(context, _currentUserServiceMock.Object, _emailServiceMock.Object,
            _quotaAllocationServiceMock.Object,
            new Infrastructure.Services.DataHandoverEngine(context, Microsoft.Extensions.Logging.Abstractions.NullLogger<Infrastructure.Services.DataHandoverEngine>.Instance),
            _physicalRelocatorMock.Object,
            _folderProvisioningMock.Object,
            new CleanArchCqrs.Application.Features.Quota.Services.PendingQuotaRequestCanceller(context),
            new Mock<CleanArchCqrs.Application.Common.Interfaces.IQuotaNotificationService>().Object,
            _loggerMock.Object);

    private static (Tenant tenant, Department dept, Role deptAdminRole, Role employeeRole) SeedBaseData(Infrastructure.Persistence.AppDbContext context)
    {
        var tenant = new Tenant(Guid.NewGuid(), "Acme Corp", "ACME", 50L * 1024 * 1024 * 1024);
        context.Tenants.Add(tenant);

        var dept = new Department(Guid.NewGuid(), tenant.Id, "Phòng Kỹ Thuật", "TECH")
        {
            StorageQuotaBytes = 20L * 1024 * 1024 * 1024,
            StorageUsedBytes = 2L * 1024 * 1024 * 1024
        };
        context.Departments.Add(dept);

        var deptAdminRole = new Role(Guid.NewGuid(), "DepartmentAdmin", "Trưởng phòng");
        var employeeRole = new Role(Guid.NewGuid(), "Employee", "Nhân viên");
        context.Roles.AddRange(deptAdminRole, employeeRole);

        context.SaveChanges();
        return (tenant, dept, deptAdminRole, employeeRole);
    }

    [Fact]
    public async Task Handle_InviteNewDepartmentLead_Email_Success_CreatesUserAndTransfersDataAndSendsEmail()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, deptAdminRole, _) = SeedBaseData(context);
        _currentUserServiceMock.Setup(s => s.TenantId).Returns(tenant.Id);
        _currentUserServiceMock.Setup(s => s.UserId).Returns(Guid.NewGuid());
        _passwordHasherMock.Setup(p => p.HashPassword(It.IsAny<string>())).Returns("hashed_random_pw");

        // Tạo OldAdmin
        var oldAdmin = new User(tenant.Id, dept.Id, "old_lead@acme.com", "Old", "Lead", "0901234567");
        context.Users.Add(oldAdmin);
        context.UserRoles.Add(new UserRole { UserId = oldAdmin.Id, RoleId = deptAdminRole.Id });

        var oldQuota = new UserStorageQuota
        {
            Id = Guid.NewGuid(),
            UserId = oldAdmin.Id,
            DepartmentId = dept.Id,
            QuotaBytes = 2L * 1024 * 1024 * 1024,
            UsedBytes = 500L * 1024 * 1024
        };
        context.UserStorageQuotas.Add(oldQuota);

        var oldFolder = new Folder
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            OwnerId = oldAdmin.Id,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = oldAdmin.Id,
            Name = "Dự án bảo mật",
            ParentFolderId = null
        };
        context.Folders.Add(oldFolder);

        var oldFile = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            OwningDepartmentId = dept.Id,
            OwnerId = oldAdmin.Id,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = oldAdmin.Id,
            FolderId = null,
            Name = "KeHoach.xlsx",
            SizeBytes = 1024 * 1024,
            StorageKey = "key_file_1"
        };
        context.FileEntries.Add(oldFile);

        await context.SaveChangesAsync();

        var handler = CreateHandler(context);
        var command = new OffboardDepartmentAdminCommand(
            TenantId: tenant.Id,
            DepartmentAdminId: oldAdmin.Id,
            TargetUserId: null,
            NewAdminEmail: "brand_new_lead@acme.com",
            NewAdminFirstName: "Alex",
            NewAdminLastName: "Vương",
            NewAdminPhoneNumber: "0909999999",
            HandoverReason: "Chuyển giao cho Trưởng phòng mới tuyển dụng"
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value!.TransferredFilesCount.Should().Be(1);
        result.Value.TransferredFoldersCount.Should().Be(1);
        result.Value.IsNewDepartmentLeadAssigned.Should().BeTrue();

        // 1. Kiểm tra OldAdmin bị khóa và tăng version
        var oldAdminDb = await context.Users.FindAsync(oldAdmin.Id);
        oldAdminDb!.IsActive.Should().BeFalse();
        oldAdminDb.AuthorizationVersion.Should().Be(2);

        // 2. Kiểm tra User mới được tạo trong CSDL
        var newUser = await context.Users.FirstOrDefaultAsync(u => u.Email == "brand_new_lead@acme.com");
        newUser.Should().NotBeNull();
        newUser!.IsActive.Should().BeTrue(); // Invited users are provisioned with IsActive=true (Auth's Ready=false prevents login)
        newUser.EmailConfirmed.Should().BeFalse();
        newUser.DepartmentId.Should().Be(dept.Id);

        // Role DepartmentAdmin
        var newUserRoles = await context.UserRoles.Where(ur => ur.UserId == newUser.Id).ToListAsync();
        newUserRoles.Should().Contain(ur => ur.RoleId == deptAdminRole.Id);

        // DMS không lưu token; Auth Service sở hữu Invitation

        // 3. Kiểm tra Thư mục bàn giao [Bàn giao] trong drive cá nhân của TP mới (MarkPendingHandover)
        var handoverFolder = await context.Folders.FindAsync(result.Value.HandoverFolderId);
        handoverFolder.Should().NotBeNull();
        handoverFolder!.DriveKind.Should().Be(DriveKind.Personal);
        handoverFolder.IsPendingHandover.Should().BeTrue();

        var oldFolderDb = await context.Folders.FindAsync(oldFolder.Id);
        oldFolderDb!.DriveKind.Should().Be(DriveKind.Personal);
        oldFolderDb.ParentFolderId.Should().Be(handoverFolder.Id);

        var oldFileDb = await context.FileEntries.FindAsync(oldFile.Id);
        oldFileDb!.DriveKind.Should().Be(DriveKind.Personal);
        oldFileDb.FolderId.Should().Be(handoverFolder.Id);

        // 4. Quota quản lý qua QuotaAllocation/shared drive — không còn UserStorageQuota trực tiếp
        var newUserQuota = await context.UserStorageQuotas.FirstOrDefaultAsync(q => q.UserId == newUser.Id);
        newUserQuota.Should().BeNull("quota is now managed via QuotaAllocation in shared drive");

        // 5. Kiểm tra email được gửi
        _emailServiceMock.Verify(e => e.SendDepartmentAdminInvitationAsync(
            "brand_new_lead@acme.com",
            "Alex Vương",
            "Acme Corp",
            "Phòng Kỹ Thuật",
            It.IsAny<string>(),
            It.IsAny<CancellationToken>()
        ), Times.Once);
    }

    [Fact]
    public async Task Handle_DesignatedEmployee_SameDepartment_Success_PromotesStaffToDepartmentAdmin()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, deptAdminRole, employeeRole) = SeedBaseData(context);
        _currentUserServiceMock.Setup(s => s.TenantId).Returns(tenant.Id);

        var oldAdmin = new User(tenant.Id, dept.Id, "lead@acme.com", "Old", "Lead", null);
        context.Users.Add(oldAdmin);
        context.UserRoles.Add(new UserRole { UserId = oldAdmin.Id, RoleId = deptAdminRole.Id });

        var staff = new User(tenant.Id, dept.Id, "staff@acme.com", "Senior", "Staff", null);
        context.Users.Add(staff);
        context.UserRoles.Add(new UserRole { UserId = staff.Id, RoleId = employeeRole.Id });

        await context.SaveChangesAsync();

        var handler = CreateHandler(context);
        var command = new OffboardDepartmentAdminCommand(
            TenantId: tenant.Id,
            DepartmentAdminId: oldAdmin.Id,
            TargetUserId: staff.Id
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.IsNewDepartmentLeadAssigned.Should().BeTrue();
        result.Value.TargetUserId.Should().Be(staff.Id);

        // Nhân viên lập tức được thăng chức lên làm Trưởng phòng mới của phòng ban (chứ không chỉ là cầm tài liệu)
        var staffRoles = await context.UserRoles.Where(ur => ur.UserId == staff.Id).ToListAsync();
        staffRoles.Should().Contain(ur => ur.RoleId == deptAdminRole.Id);
        staffRoles.Should().NotContain(ur => ur.RoleId == employeeRole.Id);
        staffRoles.Should().HaveCount(1);

        var staffDb = await context.Users.FindAsync(staff.Id);
        staffDb!.AuthorizationVersion.Should().Be(2);
        staffDb.DepartmentId.Should().Be(dept.Id);
    }

    [Fact]
    public async Task Handle_InterimTenantAdmin_Success_KeepsLeadVacant()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, deptAdminRole, _) = SeedBaseData(context);
        var tenantAdminRole = new Role(Guid.NewGuid(), "TenantAdmin", "Quản trị viên Tổ chức");
        context.Roles.Add(tenantAdminRole);

        _currentUserServiceMock.Setup(s => s.TenantId).Returns(tenant.Id);

        var oldAdmin = new User(tenant.Id, dept.Id, "lead@acme.com", "Old", "Lead", null);
        context.Users.Add(oldAdmin);
        context.UserRoles.Add(new UserRole { UserId = oldAdmin.Id, RoleId = deptAdminRole.Id });

        var tenantAdmin = new User(tenant.Id, null, "admin@acme.com", "Tenant", "Admin", null);
        context.Users.Add(tenantAdmin);
        context.UserRoles.Add(new UserRole { UserId = tenantAdmin.Id, RoleId = tenantAdminRole.Id });

        await context.SaveChangesAsync();

        var handler = CreateHandler(context);
        var command = new OffboardDepartmentAdminCommand(
            TenantId: tenant.Id,
            DepartmentAdminId: oldAdmin.Id,
            TargetUserId: tenantAdmin.Id
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.IsNewDepartmentLeadAssigned.Should().BeFalse();
        result.Value.TargetUserId.Should().Be(tenantAdmin.Id);

        // TenantAdmin giữ nguyên vai trò, không bị gán vai trò DepartmentAdmin
        var adminRoles = await context.UserRoles.Where(ur => ur.UserId == tenantAdmin.Id).ToListAsync();
        adminRoles.Should().NotContain(ur => ur.RoleId == deptAdminRole.Id);
    }

    [Fact]
    public async Task Handle_ExplicitInterimHold_WithoutTargetUser_Success_MovesToSharedDriveAndKeepsLeadVacant()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, deptAdminRole, _) = SeedBaseData(context);
        _currentUserServiceMock.Setup(s => s.TenantId).Returns(tenant.Id);
        var currentAdminId = Guid.NewGuid();
        _currentUserServiceMock.Setup(s => s.UserId).Returns(currentAdminId);

        var oldAdmin = new User(tenant.Id, dept.Id, "lead@acme.com", "Old", "Lead", null);
        context.Users.Add(oldAdmin);
        context.UserRoles.Add(new UserRole { UserId = oldAdmin.Id, RoleId = deptAdminRole.Id });

        await context.SaveChangesAsync();

        var handler = CreateHandler(context);
        var command = new OffboardDepartmentAdminCommand(
            TenantId: tenant.Id,
            DepartmentAdminId: oldAdmin.Id,
            TargetUserId: null,
            Scenario: DepartmentAdminOffboardScenario.InterimHold
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.IsNewDepartmentLeadAssigned.Should().BeFalse();

        var deptDb = await context.Departments.FindAsync(dept.Id);
        deptDb!.VacantLeadUserId.Should().NotBeNull();
        result.Value.HandoverFolderId.Should().BeNull();
    }

    [Fact]
    public async Task Handle_DesignatedEmployee_DifferentDepartment_ReturnsFailure()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, deptA, deptAdminRole, employeeRole) = SeedBaseData(context);
        _currentUserServiceMock.Setup(s => s.TenantId).Returns(tenant.Id);

        var deptB = new Department(Guid.NewGuid(), tenant.Id, "Phòng Kế Toán", "ACC");
        context.Departments.Add(deptB);

        var oldAdmin = new User(tenant.Id, deptA.Id, "lead_tech@acme.com", "Tech", "Lead", null);
        context.Users.Add(oldAdmin);
        context.UserRoles.Add(new UserRole { UserId = oldAdmin.Id, RoleId = deptAdminRole.Id });

        var staffB = new User(tenant.Id, deptB.Id, "staff_acc@acme.com", "Acc", "Staff", null);
        context.Users.Add(staffB);
        context.UserRoles.Add(new UserRole { UserId = staffB.Id, RoleId = employeeRole.Id });

        await context.SaveChangesAsync();

        var handler = CreateHandler(context);
        var command = new OffboardDepartmentAdminCommand(
            TenantId: tenant.Id,
            DepartmentAdminId: oldAdmin.Id,
            TargetUserId: staffB.Id
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("Nhân sự được chỉ định nhận bàn giao phải thuộc cùng phòng ban");
    }

    [Fact]
    public async Task Handle_SelfHandover_ReturnsFailure()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, deptAdminRole, _) = SeedBaseData(context);
        _currentUserServiceMock.Setup(s => s.TenantId).Returns(tenant.Id);

        var oldAdmin = new User(tenant.Id, dept.Id, "lead@acme.com", "Old", "Lead", null);
        context.Users.Add(oldAdmin);
        context.UserRoles.Add(new UserRole { UserId = oldAdmin.Id, RoleId = deptAdminRole.Id });
        await context.SaveChangesAsync();

        var handler = CreateHandler(context);
        var command = new OffboardDepartmentAdminCommand(
            TenantId: tenant.Id,
            DepartmentAdminId: oldAdmin.Id,
            TargetUserId: oldAdmin.Id
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("Không thể tự bàn giao dữ liệu cho chính người đang nghỉ việc");
    }

    [Fact]
    public async Task Handle_InactiveOldAdmin_ReturnsFailure_WhenAlreadyInactive()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, deptAdminRole, _) = SeedBaseData(context);
        _currentUserServiceMock.Setup(s => s.TenantId).Returns(tenant.Id);

        var oldAdmin = new User(tenant.Id, dept.Id, "lead@acme.com", "Old", "Lead", null);
        oldAdmin.Inactive(); // Tài khoản đã bị khóa từ trước
        context.Users.Add(oldAdmin);
        context.UserRoles.Add(new UserRole { UserId = oldAdmin.Id, RoleId = deptAdminRole.Id });

        var targetUser = new User(tenant.Id, dept.Id, "target@acme.com", "Target", "User", null);
        context.Users.Add(targetUser);
        await context.SaveChangesAsync();

        var handler = CreateHandler(context);
        var command = new OffboardDepartmentAdminCommand(
            TenantId: tenant.Id,
            DepartmentAdminId: oldAdmin.Id,
            TargetUserId: targetUser.Id
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Be("Tài khoản Trưởng phòng cần vô hiệu hóa không tồn tại hoặc đã bị khóa trước đó.");
    }

    [Fact]
    public async Task Handle_NonExistentOldAdmin_ReturnsFailure()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, _, _) = SeedBaseData(context);
        _currentUserServiceMock.Setup(s => s.TenantId).Returns(tenant.Id);

        var targetUser = new User(tenant.Id, dept.Id, "target@acme.com", "Target", "User", null);
        context.Users.Add(targetUser);
        await context.SaveChangesAsync();

        var handler = CreateHandler(context);
        var command = new OffboardDepartmentAdminCommand(
            TenantId: tenant.Id,
            DepartmentAdminId: Guid.NewGuid(), // ID không tồn tại
            TargetUserId: targetUser.Id
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("không tồn tại");
    }

    [Fact]
    public async Task Handle_InflightUploadSession_AbortsPendingSessionsAndReleasesReservations()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, deptAdminRole, _) = SeedBaseData(context);
        _currentUserServiceMock.Setup(s => s.TenantId).Returns(tenant.Id);

        var oldAdmin = new User(tenant.Id, dept.Id, "lead@acme.com", "Old", "Lead", null);
        context.Users.Add(oldAdmin);
        context.UserRoles.Add(new UserRole { UserId = oldAdmin.Id, RoleId = deptAdminRole.Id });

        var targetUser = new User(tenant.Id, dept.Id, "target@acme.com", "Target", "User", null);
        context.Users.Add(targetUser);

        var uploadSession = new FileUploadSession
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            UserId = oldAdmin.Id,
            FileName = "large_video.mp4",
            Status = FileUploadStatus.Pending,
            ReservedBytes = 100L * 1024 * 1024
        };
        context.FileUploadSessions.Add(uploadSession);

        var reservation = new QuotaReservation
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            UserId = oldAdmin.Id,
            DepartmentId = dept.Id,
            SizeBytes = 100L * 1024 * 1024,
            State = QuotaReservationState.Pending
        };
        context.QuotaReservations.Add(reservation);

        await context.SaveChangesAsync();

        var handler = CreateHandler(context);
        var command = new OffboardDepartmentAdminCommand(
            TenantId: tenant.Id,
            DepartmentAdminId: oldAdmin.Id,
            TargetUserId: targetUser.Id
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.AbortedUploadSessionsCount.Should().Be(1);

        var sessionDb = await context.FileUploadSessions.FindAsync(uploadSession.Id);
        sessionDb!.Status.Should().Be(FileUploadStatus.Failed);
        sessionDb.ReservedBytes.Should().Be(0);

        var reservationDb = await context.QuotaReservations.FindAsync(reservation.Id);
        reservationDb!.State.Should().Be(QuotaReservationState.Released);
        reservationDb.SizeBytes.Should().Be(0);
    }

    [Fact]
    public async Task OffboardDeptAdmin_LinkedFile_EndsInTargetFolder_NotInChiaSeTu()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, deptAdminRole, _) = SeedBaseData(context);
        _currentUserServiceMock.Setup(s => s.TenantId).Returns(tenant.Id);
        _currentUserServiceMock.Setup(s => s.UserId).Returns(Guid.NewGuid());
        _passwordHasherMock.Setup(p => p.HashPassword(It.IsAny<string>())).Returns("hashed");

        var oldAdmin = new User(tenant.Id, dept.Id, "old_lead@acme.com", "Old", "Lead", null);
        context.Users.Add(oldAdmin);
        context.UserRoles.Add(new UserRole { UserId = oldAdmin.Id, RoleId = deptAdminRole.Id });

        var targetFolderId = Guid.NewGuid();

        // A personal file that was linked to dept shared via DepartmentSharedLink
        var linkedFile = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            OwningDepartmentId = dept.Id,
            OwnerId = oldAdmin.Id,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = oldAdmin.Id,
            Name = "linked-doc.docx",
            SizeBytes = 2_000_000L,
            StorageKey = $"key-{Guid.NewGuid():N}"
        };
        context.FileEntries.Add(linkedFile);

        var link = new DepartmentSharedLink
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            FileEntryId = linkedFile.Id,
            TargetFolderId = targetFolderId,
            SharedByUserId = oldAdmin.Id
        };
        context.DepartmentSharedLinks.Add(link);

        await context.SaveChangesAsync();

        _quotaAllocationServiceMock
            .Setup(q => q.MoveFileQuotaAsync(
                QuotaOwnerKind.User, oldAdmin.Id,
                QuotaOwnerKind.DepartmentShared, dept.Id,
                It.IsAny<IReadOnlyCollection<Guid>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(2_000_000L);

        var materializerSvc = new CleanArchCqrs.Application.Features.Drive.Services.DepartmentSharedLinkMaterializer(
            context, _quotaAllocationServiceMock.Object);

        var handler = new OffboardDepartmentAdminCommandHandler(
            context,
            _currentUserServiceMock.Object,
            _emailServiceMock.Object,
            _quotaAllocationServiceMock.Object,
            new Infrastructure.Services.DataHandoverEngine(context, Microsoft.Extensions.Logging.Abstractions.NullLogger<Infrastructure.Services.DataHandoverEngine>.Instance),
            _physicalRelocatorMock.Object,
            _folderProvisioningMock.Object,
            new CleanArchCqrs.Application.Features.Quota.Services.PendingQuotaRequestCanceller(context),
            new Mock<CleanArchCqrs.Application.Common.Interfaces.IQuotaNotificationService>().Object,
            _loggerMock.Object,
            materializer: materializerSvc);

        var command = new OffboardDepartmentAdminCommand(
            TenantId: tenant.Id,
            DepartmentAdminId: oldAdmin.Id,
            Scenario: DepartmentAdminOffboardScenario.InterimHold
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue(result.Error);

        var fileDb = await context.FileEntries.FindAsync(linkedFile.Id);
        fileDb!.DriveKind.Should().Be(DriveKind.DepartmentShared,
            "linked file must be materialized into Kho chung during offboard");
        fileDb.DriveOwnerId.Should().Be(dept.Id);
        fileDb.FolderId.Should().Be(targetFolderId,
            "file must end in the link's TargetFolderId, not in a ChiaSe/handover folder");

        // The link must be removed
        context.DepartmentSharedLinks.Local.Should().NotContain(l => l.Id == link.Id);
    }
}
