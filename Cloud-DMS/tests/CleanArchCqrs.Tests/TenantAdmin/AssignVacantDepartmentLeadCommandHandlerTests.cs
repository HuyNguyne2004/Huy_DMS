using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.TenantAdmin.Commands.AssignVacantDepartmentLead;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.TenantAdmin;

public class AssignVacantDepartmentLeadCommandHandlerTests
{
    private readonly Mock<ICurrentUserService> _currentUserServiceMock = new();
    private readonly Mock<IPasswordHasher> _passwordHasherMock = new();
    private readonly Mock<IEmailService> _emailServiceMock = new();
    private readonly Mock<ILogger<AssignVacantDepartmentLeadCommandHandler>> _loggerMock = new();
    private readonly Mock<IHandoverPhysicalRelocator> _physicalRelocatorMock = new();
    private readonly Mock<CleanArchCqrs.Application.Features.Quota.Services.IAccountFolderProvisioningService> _folderProvisioningMock = new();
    private readonly Mock<IQuotaAllocationService> _quotaAllocationServiceMock = new();

    private AssignVacantDepartmentLeadCommandHandler CreateHandler(Infrastructure.Persistence.AppDbContext context) =>
        new(context, _currentUserServiceMock.Object, _emailServiceMock.Object,
            new CleanArchCqrs.Application.Features.Quota.Services.PendingQuotaRequestCanceller(context),
            new Mock<CleanArchCqrs.Application.Common.Interfaces.IQuotaNotificationService>().Object,
            new CleanArchCqrs.Infrastructure.Services.DataHandoverEngine(context, Microsoft.Extensions.Logging.Abstractions.NullLogger<CleanArchCqrs.Infrastructure.Services.DataHandoverEngine>.Instance),
            _physicalRelocatorMock.Object,
            _folderProvisioningMock.Object,
            _quotaAllocationServiceMock.Object,
            _loggerMock.Object);

    private static (Tenant tenant, Department dept, Role deptAdminRole, Role employeeRole, User tenantAdmin) SeedBaseData(Infrastructure.Persistence.AppDbContext context)
    {
        var tenant = new Tenant(Guid.NewGuid(), "Acme Corp", "ACME", 100L * 1024 * 1024 * 1024);
        context.Tenants.Add(tenant);

        var dept = new Department(Guid.NewGuid(), tenant.Id, "Phòng Kỹ Thuật", "TECH")
        {
            StorageQuotaBytes = 50L * 1024 * 1024 * 1024,
            StorageUsedBytes = 10L * 1024 * 1024 * 1024,
            VacantLeadQuotaBytes = 20L * 1024 * 1024 * 1024 // 20GB tạm giữ của Lead cũ
        };
        context.Departments.Add(dept);

        var deptAdminRole = new Role(Guid.NewGuid(), "DepartmentAdmin", "Trưởng phòng");
        var employeeRole = new Role(Guid.NewGuid(), "Employee", "Nhân viên");
        var tenantAdminRole = new Role(Guid.NewGuid(), "TenantAdmin", "Quản trị viên Tổ chức");
        context.Roles.AddRange(deptAdminRole, employeeRole, tenantAdminRole);

        var tenantAdmin = new User(tenant.Id, null, "admin@acme.com", "Tenant", "Admin", "0900000000");
        context.Users.Add(tenantAdmin);
        context.UserRoles.Add(new UserRole { UserId = tenantAdmin.Id, RoleId = tenantAdminRole.Id });

        var tenantAdminQuota = new UserStorageQuota
        {
            Id = Guid.NewGuid(),
            UserId = tenantAdmin.Id,
            DepartmentId = null,
            QuotaBytes = 50L * 1024 * 1024 * 1024,
            UsedBytes = 1L * 1024 * 1024 * 1024 // 1GB
        };
        context.UserStorageQuotas.Add(tenantAdminQuota);

        context.SaveChanges();
        return (tenant, dept, deptAdminRole, employeeRole, tenantAdmin);
    }

    [Fact]
    public async Task Handle_InternalPromotion_Success_PromotesStaffAndTransfersFolderAndQuota()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, deptAdminRole, employeeRole, tenantAdmin) = SeedBaseData(context);
        _currentUserServiceMock.Setup(s => s.TenantId).Returns(tenant.Id);
        _currentUserServiceMock.Setup(s => s.UserId).Returns(tenantAdmin.Id);

        // Tạo nhân viên trong phòng
        var staff = new User(tenant.Id, dept.Id, "staff@acme.com", "Bình", "Nguyễn", "0911222333");
        context.Users.Add(staff);
        context.UserRoles.Add(new UserRole { UserId = staff.Id, RoleId = employeeRole.Id });

        var staffQuota = new UserStorageQuota
        {
            Id = Guid.NewGuid(),
            UserId = staff.Id,
            DepartmentId = dept.Id,
            QuotaBytes = 5L * 1024 * 1024 * 1024, // 5GB
            UsedBytes = 200L * 1024 * 1024 // 200MB
        };
        context.UserStorageQuotas.Add(staffQuota);

        // Tạo folder tạm giữ do TenantAdmin giữ
        var handoverFolder = new Folder
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            OwnerId = tenantAdmin.Id,
            Name = "Bàn giao kỹ thuật",
            ParentFolderId = null
        };
        context.Folders.Add(handoverFolder);
        dept.InterimHandoverFolderId = handoverFolder.Id;

        // Tạo file trong folder bàn giao
        var transferredFile = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            OwningDepartmentId = dept.Id,
            OwnerId = tenantAdmin.Id,
            FolderId = handoverFolder.Id,
            Name = "Architecture_Doc.pdf",
            SizeBytes = 500L * 1024 * 1024, // 500MB
            StorageKey = "s3_key_transferred_file"
        };
        context.FileEntries.Add(transferredFile);

        await context.SaveChangesAsync();

        var handler = CreateHandler(context);
        var command = new AssignVacantDepartmentLeadCommand(
            TenantId: tenant.Id,
            DepartmentId: dept.Id,
            TargetUserId: staff.Id,
            NewAdminEmail: null,
            NewAdminFirstName: null,
            NewAdminLastName: null,
            NewAdminPhoneNumber: null
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.Error.Should().BeNull();
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value!.IsInternalPromotion.Should().BeTrue();
        result.Value.NewDepartmentAdminId.Should().Be(staff.Id);
        result.Value.NewDepartmentAdminEmail.Should().Be("staff@acme.com");
        result.Value.TransferredFolderId.Should().Be(handoverFolder.Id);
        result.Value.TransferredFilesCount.Should().Be(1);
        result.Value.TransferredBytes.Should().Be(500L * 1024 * 1024);
        result.Value.NewAdminTotalQuotaBytes.Should().Be(5L * 1024 * 1024 * 1024); // Internal promotion retains staff quota

        // Kiểm tra User nhân viên được thăng chức
        var staffDb = await context.Users.FindAsync(staff.Id);
        staffDb!.AuthorizationVersion.Should().Be(2); // Tăng version để invalidate token cũ
        var staffRoles = await context.UserRoles.Where(ur => ur.UserId == staff.Id).ToListAsync();
        staffRoles.Should().Contain(ur => ur.RoleId == deptAdminRole.Id);
        staffRoles.Should().NotContain(ur => ur.RoleId == employeeRole.Id);
        staffRoles.Should().HaveCount(1);

        // Kiểm tra Quota — quota không thay đổi vì quản lý qua QuotaAllocation/shared drive
        var updatedStaffQuota = await context.UserStorageQuotas.FirstOrDefaultAsync(q => q.UserId == staff.Id);
        updatedStaffQuota!.QuotaBytes.Should().Be(5L * 1024 * 1024 * 1024); // Stays at original 5GB
        updatedStaffQuota.UsedBytes.Should().Be(200L * 1024 * 1024); // Unchanged

        // Kiểm tra TenantAdmin UsedBytes không thay đổi (không còn trừ quota thủ công)
        var updatedTenantAdminQuota = await context.UserStorageQuotas.FirstOrDefaultAsync(q => q.UserId == tenantAdmin.Id);
        updatedTenantAdminQuota!.UsedBytes.Should().Be(1L * 1024 * 1024 * 1024); // Unchanged

        // Kiểm tra quyền sở hữu folder và file đã chuyển giao sang staff
        var folderDb = await context.Folders.FindAsync(handoverFolder.Id);
        folderDb!.OwnerId.Should().Be(staff.Id);
        folderDb.ParentFolderId.Should().BeNull(); // Đưa về root của staff

        var fileDb = await context.FileEntries.FindAsync(transferredFile.Id);
        fileDb!.OwnerId.Should().Be(staff.Id);

        // Kiểm tra trạng thái khuyết trên Department được reset
        var deptDb = await context.Departments.FindAsync(dept.Id);
        deptDb!.VacantLeadQuotaBytes.Should().BeNull();
        deptDb.InterimHandoverFolderId.Should().BeNull();
    }

    [Fact]
    public async Task Handle_InviteNewDepartmentLead_Email_Success_CreatesUserAndTransfersDataAndSendsEmail()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, deptAdminRole, _, tenantAdmin) = SeedBaseData(context);
        _currentUserServiceMock.Setup(s => s.TenantId).Returns(tenant.Id);
        _currentUserServiceMock.Setup(s => s.UserId).Returns(tenantAdmin.Id);
        _passwordHasherMock.Setup(p => p.HashPassword(It.IsAny<string>())).Returns("mock_hashed_pw");

        // Tạo folder tạm giữ
        var handoverFolder = new Folder
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            OwnerId = tenantAdmin.Id,
            Name = "Kho bàn giao",
            ParentFolderId = null
        };
        context.Folders.Add(handoverFolder);
        dept.InterimHandoverFolderId = handoverFolder.Id;

        await context.SaveChangesAsync();

        var handler = CreateHandler(context);
        var command = new AssignVacantDepartmentLeadCommand(
            TenantId: tenant.Id,
            DepartmentId: dept.Id,
            TargetUserId: null,
            NewAdminEmail: "brand_new_lead@acme.com",
            NewAdminFirstName: "Alex",
            NewAdminLastName: "Vương",
            NewAdminPhoneNumber: "0909999999"
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value!.IsInternalPromotion.Should().BeFalse();
        result.Value.IsInvitationEmailSent.Should().BeTrue();
        result.Value.NewDepartmentAdminEmail.Should().Be("brand_new_lead@acme.com");
        result.Value.NewAdminTotalQuotaBytes.Should().Be(0L); // New invited lead has 0 quota

        // Kiểm tra User mới được tạo
        var newLead = await context.Users.FirstOrDefaultAsync(u => u.Email == "brand_new_lead@acme.com");
        newLead.Should().NotBeNull();
        newLead!.IsActive.Should().BeTrue(); // Invited users are provisioned with IsActive=true (Auth's Ready=false prevents login)
        newLead.DepartmentId.Should().Be(dept.Id);

        // DMS không lưu token; Auth Service sở hữu Invitation

        // Kiểm tra role DepartmentAdmin được gán
        var leadRoles = await context.UserRoles.Where(ur => ur.UserId == newLead.Id).ToListAsync();
        leadRoles.Should().Contain(ur => ur.RoleId == deptAdminRole.Id);

        // Quota không còn tạo trực tiếp — quản lý qua QuotaAllocation/shared drive
        var leadQuota = await context.UserStorageQuotas.FirstOrDefaultAsync(q => q.UserId == newLead.Id);
        leadQuota.Should().BeNull("quota is now managed via QuotaAllocation in shared drive");

        // Kiểm tra gửi email mời kích hoạt
        _emailServiceMock.Verify(e => e.SendDepartmentAdminInvitationAsync(
            "brand_new_lead@acme.com",
            "Alex Vương",
            tenant.Name,
            dept.Name,
            It.IsAny<string>(),
            It.IsAny<CancellationToken>()
        ), Times.Once);

        // Kiểm tra phòng ban được reset
        var deptDb = await context.Departments.FindAsync(dept.Id);
        deptDb!.VacantLeadQuotaBytes.Should().BeNull();
        deptDb.InterimHandoverFolderId.Should().BeNull();
    }

    [Fact]
    public async Task Handle_DepartmentAlreadyHasActiveLead_ReturnsFailure()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, deptAdminRole, _, tenantAdmin) = SeedBaseData(context);
        _currentUserServiceMock.Setup(s => s.TenantId).Returns(tenant.Id);

        // Tạo Trưởng phòng đang active
        var activeLead = new User(tenant.Id, dept.Id, "active_lead@acme.com", "Active", "Lead", null);
        context.Users.Add(activeLead);
        context.UserRoles.Add(new UserRole { UserId = activeLead.Id, RoleId = deptAdminRole.Id });
        await context.SaveChangesAsync();

        var handler = CreateHandler(context);
        var command = new AssignVacantDepartmentLeadCommand(
            TenantId: tenant.Id,
            DepartmentId: dept.Id,
            TargetUserId: null,
            NewAdminEmail: "candidate@acme.com",
            NewAdminFirstName: "Candidate",
            NewAdminLastName: "One",
            NewAdminPhoneNumber: null
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("hiện đã có Trưởng phòng quản lý");
    }

    [Fact]
    public async Task Handle_InternalPromotion_StaffBelongsToDifferentDepartment_ReturnsFailure()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, deptA, _, employeeRole, tenantAdmin) = SeedBaseData(context);
        _currentUserServiceMock.Setup(s => s.TenantId).Returns(tenant.Id);

        var deptB = new Department(Guid.NewGuid(), tenant.Id, "Phòng Kế Toán", "ACC");
        context.Departments.Add(deptB);

        // Nhân viên thuộc phòng B
        var staffOtherDept = new User(tenant.Id, deptB.Id, "other_dept@acme.com", "Other", "Dept", null);
        context.Users.Add(staffOtherDept);
        context.UserRoles.Add(new UserRole { UserId = staffOtherDept.Id, RoleId = employeeRole.Id });
        await context.SaveChangesAsync();

        var handler = CreateHandler(context);
        var command = new AssignVacantDepartmentLeadCommand(
            TenantId: tenant.Id,
            DepartmentId: deptA.Id,
            TargetUserId: staffOtherDept.Id,
            NewAdminEmail: null,
            NewAdminFirstName: null,
            NewAdminLastName: null,
            NewAdminPhoneNumber: null
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("phải là nhân viên đang hoạt động trong cùng phòng ban");
    }

    [Fact]
    public async Task Handle_InviteNewLead_EmailAlreadyExistsAndActive_ReturnsFailure()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, _, _, tenantAdmin) = SeedBaseData(context);
        _currentUserServiceMock.Setup(s => s.TenantId).Returns(tenant.Id);

        var existingUser = new User(tenant.Id, null, "existing@acme.com", "Existing", "User", null);
        context.Users.Add(existingUser);
        await context.SaveChangesAsync();

        var handler = CreateHandler(context);
        var command = new AssignVacantDepartmentLeadCommand(
            TenantId: tenant.Id,
            DepartmentId: dept.Id,
            TargetUserId: null,
            NewAdminEmail: "existing@acme.com",
            NewAdminFirstName: "New",
            NewAdminLastName: "Lead",
            NewAdminPhoneNumber: null
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("đã tồn tại trong hệ thống");
    }

    [Fact]
    public async Task Handle_DepartmentNotFound_ReturnsFailure()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, _, _, _, _) = SeedBaseData(context);
        _currentUserServiceMock.Setup(s => s.TenantId).Returns(tenant.Id);

        var handler = CreateHandler(context);
        var command = new AssignVacantDepartmentLeadCommand(
            TenantId: tenant.Id,
            DepartmentId: Guid.NewGuid(), // Non-existent
            TargetUserId: null,
            NewAdminEmail: "someone@acme.com",
            NewAdminFirstName: "Test",
            NewAdminLastName: "User",
            NewAdminPhoneNumber: null
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("Phòng ban không tồn tại");
    }

    [Fact]
    public async Task Handle_TenantMismatch_ReturnsFailure()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, _, _, _) = SeedBaseData(context);
        _currentUserServiceMock.Setup(s => s.TenantId).Returns(Guid.NewGuid()); // Khác tenant.Id

        var handler = CreateHandler(context);
        var command = new AssignVacantDepartmentLeadCommand(
            TenantId: tenant.Id,
            DepartmentId: dept.Id,
            TargetUserId: null,
            NewAdminEmail: "someone@acme.com",
            NewAdminFirstName: "Test",
            NewAdminLastName: "User",
            NewAdminPhoneNumber: null
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("Không có quyền thao tác trên tổ chức khác");
    }

    /// <summary>
    /// Task 6 — Kịch bản InterimHold + Thăng chức nội bộ:
    /// TP cũ (An) có file cá nhân ở drive, quota tạm giữ 2GB.
    /// Nhân viên mới (Bình, 1GB) được thăng chức.
    /// Sau assign: file tạm giữ → drive Bình, quota chuyển sang Bình, VacantLeadUserId == null,
    /// RelocateAsync được gọi với DeleteOldAdminRoot: true.
    /// </summary>
    [Fact]
    public async Task Assign_WithVacantLead_Promotion_MovesHeldAssetsAndQuota()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, deptAdminRole, employeeRole, tenantAdmin) = SeedBaseData(context);
        _currentUserServiceMock.Setup(s => s.TenantId).Returns(tenant.Id);
        _currentUserServiceMock.Setup(s => s.UserId).Returns(tenantAdmin.Id);

        // TP cũ (An) — đã offboard, tài sản tạm giữ
        var an = new User(tenant.Id, null, "an@acme.com", "An", "Nguyễn", null);
        an.IsActive = false;
        context.Users.Add(an);

        var anQuota = new UserStorageQuota
        {
            Id = Guid.NewGuid(),
            UserId = an.Id,
            DepartmentId = dept.Id,
            QuotaBytes = 2L * 1024 * 1024 * 1024, // 2GB
            UsedBytes = 500L * 1024 * 1024
        };
        context.UserStorageQuotas.Add(anQuota);

        // File cá nhân của An còn trong drive (chưa chuyển)
        var anFolder = new Folder
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            OwnerId = an.Id,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = an.Id,
            Name = "[Bàn giao] An Nguyễn - 2024",
            ParentFolderId = null
        };
        context.Folders.Add(anFolder);

        var anFile = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            OwningDepartmentId = dept.Id,
            OwnerId = an.Id,
            DriveKind = DriveKind.Personal,
            FolderId = anFolder.Id,
            Name = "secret_doc.pdf",
            SizeBytes = 300L * 1024 * 1024,
            StorageKey = "key_an_file"
        };
        context.FileEntries.Add(anFile);

        // VacantLeadUserId trỏ vào An
        dept.VacantLeadUserId = an.Id;

        // Nhân viên Bình (1GB) sẽ được thăng chức
        var binh = new User(tenant.Id, dept.Id, "binh@acme.com", "Bình", "Trần", null);
        context.Users.Add(binh);
        context.UserRoles.Add(new UserRole { UserId = binh.Id, RoleId = employeeRole.Id });

        var binhQuota = new UserStorageQuota
        {
            Id = Guid.NewGuid(),
            UserId = binh.Id,
            DepartmentId = dept.Id,
            QuotaBytes = 1L * 1024 * 1024 * 1024, // 1GB
            UsedBytes = 0
        };
        context.UserStorageQuotas.Add(binhQuota);

        await context.SaveChangesAsync();

        // Setup mock: GetOrderedAsync trả về allocation của An (2GB)
        var anAllocation = new QuotaAllocation
        {
            Id = Guid.NewGuid(),
            OwnerKind = QuotaOwnerKind.User,
            OwnerId = an.Id,
            GrantedBytes = 2L * 1024 * 1024 * 1024,
            UsedBytes = 500L * 1024 * 1024
        };
        _quotaAllocationServiceMock
            .Setup(s => s.GetOrderedAsync(QuotaOwnerKind.User, an.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<QuotaAllocation> { anAllocation });
        _quotaAllocationServiceMock
            .Setup(s => s.TransferOwnerAsync(It.IsAny<QuotaOwnerKind>(), It.IsAny<Guid>(), It.IsAny<QuotaOwnerKind>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _physicalRelocatorMock
            .Setup(r => r.RelocateAsync(It.IsAny<HandoverRelocationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HandoverRelocationOutcome(1, 0, true));

        var handler = CreateHandler(context);
        var command = new AssignVacantDepartmentLeadCommand(
            TenantId: tenant.Id,
            DepartmentId: dept.Id,
            TargetUserId: binh.Id,
            NewAdminEmail: null,
            NewAdminFirstName: null,
            NewAdminLastName: null,
            NewAdminPhoneNumber: null
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue(result.Error ?? "");
        result.Value.Should().NotBeNull();
        result.Value!.IsInternalPromotion.Should().BeTrue();
        result.Value.QuotaToNewLeadBytes.Should().Be(2L * 1024 * 1024 * 1024);

        // VacantLeadUserId phải được reset về null
        var deptDb = await context.Departments.FindAsync(dept.Id);
        deptDb!.VacantLeadUserId.Should().BeNull();

        // RelocateAsync được gọi với DeleteOldAdminRoot: true
        _physicalRelocatorMock.Verify(r => r.RelocateAsync(
            It.Is<HandoverRelocationRequest>(req => req.DeleteOldAdminRoot == true && req.OldAdminId == an.Id),
            It.IsAny<CancellationToken>()), Times.Once);

        // ProvisionAsync được gọi cho TP mới
        _folderProvisioningMock.Verify(p => p.ProvisionAsync(binh.Id, It.IsAny<CancellationToken>()), Times.Once);

        // TransferOwnerAsync được gọi
        _quotaAllocationServiceMock.Verify(s => s.TransferOwnerAsync(
            QuotaOwnerKind.User, an.Id,
            QuotaOwnerKind.User, binh.Id,
            It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// Task 6 — Kịch bản InterimHold + Mời qua Email:
    /// ProvisionAsync được gọi trước RelocateAsync cho cả hình thức invite.
    /// </summary>
    [Fact]
    public async Task Assign_WithVacantLead_Invite_ProvisionsBeforeRelocate()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, _, _, tenantAdmin) = SeedBaseData(context);
        _currentUserServiceMock.Setup(s => s.TenantId).Returns(tenant.Id);
        _currentUserServiceMock.Setup(s => s.UserId).Returns(tenantAdmin.Id);
        _passwordHasherMock.Setup(p => p.HashPassword(It.IsAny<string>())).Returns("mock_hash");

        // TP cũ (An) — tạm giữ
        var an = new User(tenant.Id, null, "an2@acme.com", "An", "B", null);
        an.IsActive = false;
        context.Users.Add(an);
        dept.VacantLeadUserId = an.Id;
        await context.SaveChangesAsync();

        int provisionCallOrder = 0;
        int relocateCallOrder = 0;
        int callCounter = 0;

        _quotaAllocationServiceMock
            .Setup(s => s.GetOrderedAsync(QuotaOwnerKind.User, an.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<QuotaAllocation>());
        _quotaAllocationServiceMock
            .Setup(s => s.TransferOwnerAsync(It.IsAny<QuotaOwnerKind>(), It.IsAny<Guid>(), It.IsAny<QuotaOwnerKind>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _folderProvisioningMock
            .Setup(p => p.ProvisionAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CleanArchCqrs.Application.Features.Quota.Services.FolderProvisioningOutcome.Ready)
            .Callback(() => provisionCallOrder = ++callCounter);

        _physicalRelocatorMock
            .Setup(r => r.RelocateAsync(It.IsAny<HandoverRelocationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HandoverRelocationOutcome(0, 0, true))
            .Callback<HandoverRelocationRequest, CancellationToken>((_, _) => relocateCallOrder = ++callCounter);

        var handler = CreateHandler(context);
        var command = new AssignVacantDepartmentLeadCommand(
            TenantId: tenant.Id,
            DepartmentId: dept.Id,
            TargetUserId: null,
            NewAdminEmail: "new_lead_invite@acme.com",
            NewAdminFirstName: "Hoa",
            NewAdminLastName: "Lê",
            NewAdminPhoneNumber: null
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue(result.Error ?? "");

        // ProvisionAsync phải được gọi trước RelocateAsync
        provisionCallOrder.Should().BeGreaterThan(0);
        relocateCallOrder.Should().BeGreaterThan(0);
        provisionCallOrder.Should().BeLessThan(relocateCallOrder, "ProvisionAsync phải được gọi trước RelocateAsync");

        // VacantLeadUserId được reset
        var deptDb = await context.Departments.FindAsync(dept.Id);
        deptDb!.VacantLeadUserId.Should().BeNull();
    }

    /// <summary>
    /// Task 6 — Legacy backward-compatible: chỉ có InterimHandoverFolderId, không có VacantLeadUserId.
    /// Nhánh cũ hoạt động bình thường; không gọi engine.
    /// </summary>
    [Fact]
    public async Task Assign_LegacyInterimHandoverFolder_StillWorks()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, deptAdminRole, employeeRole, tenantAdmin) = SeedBaseData(context);
        _currentUserServiceMock.Setup(s => s.TenantId).Returns(tenant.Id);
        _currentUserServiceMock.Setup(s => s.UserId).Returns(tenantAdmin.Id);

        // Dữ liệu legacy: chỉ có InterimHandoverFolderId, không có VacantLeadUserId
        var legacyFolder = new Folder
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            OwnerId = tenantAdmin.Id,
            Name = "Legacy Handover",
            ParentFolderId = null
        };
        context.Folders.Add(legacyFolder);
        dept.InterimHandoverFolderId = legacyFolder.Id;
        dept.VacantLeadUserId = null; // Không có InterimHold

        var staff = new User(tenant.Id, dept.Id, "staff_legacy@acme.com", "Cường", "Lý", null);
        context.Users.Add(staff);
        context.UserRoles.Add(new UserRole { UserId = staff.Id, RoleId = employeeRole.Id });
        await context.SaveChangesAsync();

        var handler = CreateHandler(context);
        var command = new AssignVacantDepartmentLeadCommand(
            TenantId: tenant.Id,
            DepartmentId: dept.Id,
            TargetUserId: staff.Id,
            NewAdminEmail: null,
            NewAdminFirstName: null,
            NewAdminLastName: null,
            NewAdminPhoneNumber: null
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert — nhánh legacy hoạt động bình thường
        result.IsSuccess.Should().BeTrue(result.Error ?? "");
        result.Value!.TransferredFolderId.Should().Be(legacyFolder.Id);

        // Engine không được gọi vì không có VacantLeadUserId
        _quotaAllocationServiceMock.Verify(s => s.TransferOwnerAsync(
            It.IsAny<QuotaOwnerKind>(), It.IsAny<Guid>(),
            It.IsAny<QuotaOwnerKind>(), It.IsAny<Guid>(),
            It.IsAny<CancellationToken>()), Times.Never);

        // RelocateAsync không được gọi vì không có InterimHold
        _physicalRelocatorMock.Verify(r => r.RelocateAsync(
            It.IsAny<HandoverRelocationRequest>(), It.IsAny<CancellationToken>()), Times.Never);

        // Folder đã chuyển chủ sang staff
        var folderDb = await context.Folders.FindAsync(legacyFolder.Id);
        folderDb!.OwnerId.Should().Be(staff.Id);

        // InterimHandoverFolderId được reset
        var deptDb = await context.Departments.FindAsync(dept.Id);
        deptDb!.InterimHandoverFolderId.Should().BeNull();
    }
}
