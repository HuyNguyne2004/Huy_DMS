using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Services;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.AssignVacantTenantAdmin;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.CancelVacantTenantAdminInvitation;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.ResendVacantTenantAdminInvitation;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace CleanArchCqrs.Tests.SystemAdmin;

public class AssignVacantTenantAdminCommandHandlerTests
{
    private readonly Mock<ICurrentUserService> _currentUserServiceMock = new();
    private readonly Mock<IEmailService> _emailServiceMock = new();
    private readonly Mock<IPasswordHasher> _passwordHasherMock = new();
    private readonly Mock<IInvitationIssuer> _invitationIssuerMock = new();
    private readonly Mock<ILogger<AssignVacantTenantAdminCommandHandler>> _loggerMock = new();
    private readonly Mock<ILogger<ResendVacantTenantAdminInvitationCommandHandler>> _resendLoggerMock = new();
    private readonly Mock<ILogger<CancelVacantTenantAdminInvitationCommandHandler>> _cancelLoggerMock = new();

    public AssignVacantTenantAdminCommandHandlerTests()
    {
        _currentUserServiceMock.Setup(u => u.Role).Returns("SystemAdmin");
        _currentUserServiceMock.Setup(u => u.UserId).Returns(Guid.NewGuid());
        _passwordHasherMock.Setup(p => p.HashPassword(It.IsAny<string>())).Returns("hashed_default_pwd");
        _invitationIssuerMock.Setup(i => i.IssueAsync(It.IsAny<User>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("mock_invitation_token_123");
    }

    private static (Tenant tenant, Role tenantAdminRole) SeedVacantTenant(AppDbContext context)
    {
        var tenant = new Tenant(Guid.NewGuid(), "FPT Software", "FPT", 50L * 1024 * 1024 * 1024)
        {
            IsInterimManaged = true,
            VacantAdminUserId = Guid.NewGuid(),
            InterimManagedByUserId = Guid.NewGuid(),
            InterimStartedAt = DateTime.UtcNow.AddDays(-2)
        };
        context.Tenants.Add(tenant);

        var tenantAdminRole = new Role(Guid.NewGuid(), "TenantAdmin", "Quản trị viên Doanh nghiệp");
        context.Roles.Add(tenantAdminRole);

        context.SaveChanges();
        return (tenant, tenantAdminRole);
    }

    [Fact]
    public async Task Handle_AssignVacantTenantAdmin_Success_WithNewEmail_CreatesPendingUserAndTokenAndSendsGmail()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, _) = SeedVacantTenant(context);

        var handler = new AssignVacantTenantAdminCommandHandler(
            context,
            _currentUserServiceMock.Object,
            _emailServiceMock.Object,
            _loggerMock.Object,
            _invitationIssuerMock.Object
        );

        var command = new AssignVacantTenantAdminCommand(
            TenantId: tenant.Id,
            Email: "new.director@fpt.edu.vn",
            FirstName: "Nguyễn",
            LastName: "Văn An",
            PhoneNumber: "0912345678",
            Note: "Bổ nhiệm Giám đốc mới"
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value!.NewAdminEmail.Should().Be("new.director@fpt.edu.vn");
        result.Value.Status.Should().Be("InvitationSent");

        // CSDL Checks
        var createdUser = await context.Users
            .Include(u => u.UserRoles).ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.Email == "new.director@fpt.edu.vn");

        createdUser.Should().NotBeNull();
        createdUser!.TenantId.Should().Be(tenant.Id);
        createdUser.UserRoles.Should().Contain(ur => ur.Role.Name == "TenantAdmin");

        _invitationIssuerMock.Verify(i => i.IssueAsync(
            It.Is<User>(u => u.Email == "new.director@fpt.edu.vn"),
            "TenantAdminInvitation",
            It.IsAny<TimeSpan>(),
            It.IsAny<CancellationToken>()), Times.Once);

        _emailServiceMock.Verify(e => e.SendTenantAdminInvitationAsync(
            "new.director@fpt.edu.vn",
            "Nguyễn Văn An",
            tenant.Name,
            "mock_invitation_token_123",
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_AssignVacantTenantAdmin_Success_WithReusedUnassignedEmail_ReusesUserAndPreservesIdentity()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, _) = SeedVacantTenant(context);

        // Tạo sẵn cựu nhân sự tự do trong bảng Users
        var formerUser = new User(
            tenantId: null,
            departmentId: null,
            email: "former.admin@fpt.edu.vn",
            firstName: "Trần",
            lastName: "Văn B",
            phoneNumber: "0988776655"
        )
        {
            IsActive = false
        };
        context.Users.Add(formerUser);
        await context.SaveChangesAsync();

        var handler = new AssignVacantTenantAdminCommandHandler(
            context,
            _currentUserServiceMock.Object,
            _emailServiceMock.Object,
            _loggerMock.Object,
            _invitationIssuerMock.Object
        );

        var command = new AssignVacantTenantAdminCommand(
            TenantId: tenant.Id,
            Email: "former.admin@fpt.edu.vn",
            FirstName: "Trần",
            LastName: "Văn B (Mới)"
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value!.NewAdminUserId.Should().Be(formerUser.Id);

        var updatedUser = await context.Users.FindAsync(formerUser.Id);
        updatedUser!.TenantId.Should().Be(tenant.Id);
        updatedUser.Email.Should().Be("former.admin@fpt.edu.vn"); // Giữ nguyên danh tính
        updatedUser.LastName.Should().Be("Văn B (Mới)");
    }

    [Fact]
    public async Task Handle_AssignVacantTenantAdmin_Fails_WhenEmailAlreadyActive()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, _) = SeedVacantTenant(context);

        var activeUser = new User(
            tenantId: Guid.NewGuid(),
            departmentId: null,
            email: "active.admin@other.com",
            firstName: "Active",
            lastName: "User",
            phoneNumber: null
        )
        {
            IsActive = true
        };
        context.Users.Add(activeUser);
        await context.SaveChangesAsync();

        var handler = new AssignVacantTenantAdminCommandHandler(
            context,
            _currentUserServiceMock.Object,
            _emailServiceMock.Object,
            _loggerMock.Object,
            _invitationIssuerMock.Object
        );

        var command = new AssignVacantTenantAdminCommand(
            TenantId: tenant.Id,
            Email: "active.admin@other.com",
            FirstName: "Test",
            LastName: "User"
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("đã được sử dụng bởi một tài khoản đang hoạt động");
    }

    [Fact]
    public async Task Handle_AssignVacantTenantAdmin_Fails_WhenCallerNotSystemAdmin()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, _) = SeedVacantTenant(context);

        var unauthUserService = new Mock<ICurrentUserService>();
        unauthUserService.Setup(u => u.Role).Returns("TenantAdmin"); // Không phải SystemAdmin

        var handler = new AssignVacantTenantAdminCommandHandler(
            context,
            unauthUserService.Object,
            _emailServiceMock.Object,
            _loggerMock.Object,
            _invitationIssuerMock.Object
        );

        var command = new AssignVacantTenantAdminCommand(
            TenantId: tenant.Id,
            Email: "test@domain.com",
            FirstName: "A",
            LastName: "B"
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("Chỉ Quản trị viên Toàn hệ thống (SystemAdmin) mới có quyền");
    }

    [Fact]
    public async Task Handle_ResendInvitation_Success_GeneratesNew48hToken()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, tenantAdminRole) = SeedVacantTenant(context);

        var invitedUser = new User(
            tenantId: tenant.Id,
            departmentId: null,
            email: "pending.director@fpt.edu.vn",
            firstName: "Pending",
            lastName: "Lead",
            phoneNumber: null
        )
        {
            IsActive = false,
            EmailConfirmed = false
        };
        invitedUser.UserRoles.Add(new UserRole(Guid.NewGuid(), invitedUser.Id, tenantAdminRole.Id));
        context.Users.Add(invitedUser);
        await context.SaveChangesAsync();

        var handler = new ResendVacantTenantAdminInvitationCommandHandler(
            context,
            _currentUserServiceMock.Object,
            _emailServiceMock.Object,
            _resendLoggerMock.Object,
            _invitationIssuerMock.Object
        );

        // Act
        var result = await handler.Handle(new ResendVacantTenantAdminInvitationCommand(tenant.Id), CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value!.Status.Should().Be("InvitationResent");

        _invitationIssuerMock.Verify(i => i.IssueAsync(
            It.Is<User>(u => u.Id == invitedUser.Id),
            "TenantAdminInvitation",
            It.IsAny<TimeSpan>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_CancelInvitation_SmartCleanup_HardDeletesAccidentalExternalUser()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, tenantAdminRole) = SeedVacantTenant(context);

        // Người dùng được mời nhầm từ bên ngoài (chưa từng đăng nhập, chưa confirm email)
        var accidentalUser = new User(
            tenantId: tenant.Id,
            departmentId: null,
            email: "stranger@gmail.com",
            firstName: "Stranger",
            lastName: "Person",
            phoneNumber: null
        )
        {
            IsActive = false,
            EmailConfirmed = false,
            LastLoginAt = null
        };
        accidentalUser.UserRoles.Add(new UserRole(Guid.NewGuid(), accidentalUser.Id, tenantAdminRole.Id));
        context.Users.Add(accidentalUser);
        await context.SaveChangesAsync();

        var handler = new CancelVacantTenantAdminInvitationCommandHandler(
            context,
            _currentUserServiceMock.Object,
            _cancelLoggerMock.Object
        );

        // Act
        var result = await handler.Handle(new CancelVacantTenantAdminInvitationCommand(tenant.Id), CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();

        // Database Smart Cleanup verification: bản ghi User của người ngoài bị xóa hẳn khỏi CSDL
        var deletedUser = await context.Users.FindAsync(accidentalUser.Id);
        deletedUser.Should().BeNull();
    }

    // Cùng lỗi với luồng hủy lời mời nhân viên: xóa cứng hàng Users trong khi Folders.OwnerId,
    // QuotaHistories.AccountId... là RESTRICT → CSDL từ chối (lỗi 1451) → HTTP 500.
    [Fact]
    public async Task Handle_CancelInvitation_UserOwnsFolder_UnlinksInsteadOfHardDelete()
    {
        using var context = TestDbContextFactory.Create();
        var (tenant, tenantAdminRole) = SeedVacantTenant(context);

        var invitee = new User(tenant.Id, null, "owns.folder@gmail.com", "Owns", "Folder", null)
        {
            IsActive = false,
            EmailConfirmed = false,
            LastLoginAt = null
        };
        invitee.UserRoles.Add(new UserRole(Guid.NewGuid(), invitee.Id, tenantAdminRole.Id));
        context.Users.Add(invitee);
        context.Folders.Add(new Folder
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            Name = "[Bàn giao] Owns Folder",
            OwnerId = invitee.Id,
            DriveOwnerId = invitee.Id
        });
        await context.SaveChangesAsync();

        var handler = new CancelVacantTenantAdminInvitationCommandHandler(
            context, _currentUserServiceMock.Object, _cancelLoggerMock.Object);

        var result = await handler.Handle(new CancelVacantTenantAdminInvitationCommand(tenant.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        (await context.Users.FindAsync(invitee.Id)).Should().NotBeNull("không được xóa tài khoản còn bản ghi tham chiếu");
    }

    // Auth là nguồn sự thật về việc đã kích hoạt; đã kích hoạt thì không được dọn sạch tài khoản.
    [Fact]
    public async Task Handle_CancelInvitation_AuthSaysActivated_DoesNotHardDelete()
    {
        using var context = TestDbContextFactory.Create();
        var (tenant, tenantAdminRole) = SeedVacantTenant(context);

        var invitee = new User(tenant.Id, null, "active.admin@gmail.com", "Active", "Admin", null)
        {
            IsActive = false,
            EmailConfirmed = false,
            LastLoginAt = null
        };
        invitee.UserRoles.Add(new UserRole(Guid.NewGuid(), invitee.Id, tenantAdminRole.Id));
        context.Users.Add(invitee);
        await context.SaveChangesAsync();

        var activation = new Mock<IAuthIdentityClient>();
        activation.Setup(x => x.IsActivatedAsync(invitee.Id, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var handler = new CancelVacantTenantAdminInvitationCommandHandler(
            context, _currentUserServiceMock.Object, _cancelLoggerMock.Object, activation.Object);

        var result = await handler.Handle(new CancelVacantTenantAdminInvitationCommand(tenant.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        (await context.Users.FindAsync(invitee.Id)).Should().NotBeNull("tài khoản đang dùng thật không được xóa");
    }

    [Fact]
    public async Task Handle_CancelInvitation_SmartCleanup_PreservesPreExistingUserAndDetachesTenant()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, tenantAdminRole) = SeedVacantTenant(context);

        // Cựu nhân sự cũ trong hệ thống (đã từng đăng nhập hoặc đã confirm email trước đây)
        var formerStaff = new User(
            tenantId: tenant.Id,
            departmentId: null,
            email: "former.staff@company.com",
            firstName: "Old",
            lastName: "Staff",
            phoneNumber: null
        )
        {
            IsActive = false,
            EmailConfirmed = true, // Đã từng confirm email
            LastLoginAt = DateTime.UtcNow.AddMonths(-3) // Đã từng đăng nhập
        };
        formerStaff.UserRoles.Add(new UserRole(Guid.NewGuid(), formerStaff.Id, tenantAdminRole.Id));
        context.Users.Add(formerStaff);
        await context.SaveChangesAsync();

        var handler = new CancelVacantTenantAdminInvitationCommandHandler(
            context,
            _currentUserServiceMock.Object,
            _cancelLoggerMock.Object
        );

        // Act
        var result = await handler.Handle(new CancelVacantTenantAdminInvitationCommand(tenant.Id), CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();

        // Database Smart Cleanup verification: Bản ghi cựu nhân sự VẪN CÒN, chỉ bị tách TenantId
        var preservedUser = await context.Users.FindAsync(formerStaff.Id);
        preservedUser.Should().NotBeNull();
        preservedUser!.TenantId.Should().BeNull();
        preservedUser.IsActive.Should().BeFalse();
    }
}
