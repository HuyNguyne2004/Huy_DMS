using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Services;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.OffboardTenantAdmin;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Services;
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

public class OffboardTenantAdminCommandHandlerTests
{
    private readonly Mock<ICurrentUserService> _currentUserServiceMock = new();
    private readonly Mock<IPasswordHasher> _passwordHasherMock = new();
    private readonly Mock<IEmailService> _emailServiceMock = new();
    private readonly Mock<IDateTimeProvider> _dateTimeProviderMock = new();
    private readonly Mock<ILogger<OffboardTenantAdminCommandHandler>> _loggerMock = new();
    private readonly Mock<IInvitationIssuer> _invitationIssuerMock = new();

    public OffboardTenantAdminCommandHandlerTests()
    {
        _dateTimeProviderMock.Setup(d => d.UtcNow).Returns(new DateTime(2026, 11, 7, 12, 0, 0, DateTimeKind.Utc));
        _passwordHasherMock.Setup(p => p.HashPassword(It.IsAny<string>())).Returns("hashed_default_pwd");
        _invitationIssuerMock.Setup(i => i.IssueAsync(It.IsAny<User>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("mock_offboard_token_123");
    }

    private OffboardTenantAdminCommandHandler CreateHandler(AppDbContext context)
    {
        var handoverEngine = new DataHandoverEngine(context, NullLogger<DataHandoverEngine>.Instance);
        var pendingCanceller = new PendingQuotaRequestCanceller(context);

        return new OffboardTenantAdminCommandHandler(
            context,
            _currentUserServiceMock.Object,
            _emailServiceMock.Object,
            handoverEngine,
            pendingCanceller,
            _dateTimeProviderMock.Object,
            _loggerMock.Object,
            _invitationIssuerMock.Object
        );
    }

    private static (Tenant tenant, Role tenantAdminRole) SeedBaseData(AppDbContext context)
    {
        var tenant = new Tenant(Guid.NewGuid(), "FPT Software", "FPT", 100L * 1024 * 1024 * 1024);
        context.Tenants.Add(tenant);

        var tenantAdminRole = new Role(Guid.NewGuid(), "TenantAdmin", "Quản trị viên Doanh nghiệp");
        context.Roles.Add(tenantAdminRole);

        context.SaveChanges();
        return (tenant, tenantAdminRole);
    }

    [Fact]
    public async Task Handle_InterimTakeover_Success_SetsIsInterimManagedTrueAndRecordsVacantAdminAndZeroFileTransfer()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, tenantAdminRole) = SeedBaseData(context);
        var sysAdminId = Guid.NewGuid();
        _currentUserServiceMock.Setup(s => s.UserId).Returns(sysAdminId);
        _currentUserServiceMock.Setup(s => s.Role).Returns("SystemAdmin");

        var oldAdmin = new User(tenant.Id, null, "admin_old@fpt.com", "Old", "Admin", "0901112233");
        context.Users.Add(oldAdmin);
        context.UserRoles.Add(new UserRole(Guid.NewGuid(), oldAdmin.Id, tenantAdminRole.Id));

        // Tạo phòng ban và file bên dưới để kiểm chứng Zero File Transfer
        var dept = new Department(Guid.NewGuid(), tenant.Id, "Phòng Kỹ Thuật", "TECH");
        context.Departments.Add(dept);

        var file = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            Name = "TaiLieuKienTruc.pdf",
            SizeBytes = 1024 * 1024,
            OwnerId = Guid.NewGuid(),
            DriveKind = DriveKind.DepartmentShared,
            StorageKey = "s3://bucket/dept/file.pdf"
        };
        context.FileEntries.Add(file);
        context.SaveChanges();

        var handler = CreateHandler(context);
        var command = new OffboardTenantAdminCommand(
            TenantId: tenant.Id,
            TenantAdminId: oldAdmin.Id,
            Scenario: TenantAdminOffboardScenario.InterimTakeover,
            Reason: "Nghỉ việc chuyển công tác."
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value.Scenario.Should().Be(TenantAdminOffboardScenario.InterimTakeover);

        // Kiểm tra User bị vô hiệu hóa
        var deactivatedUser = await context.Users.FindAsync(oldAdmin.Id);
        deactivatedUser!.IsActive.Should().BeFalse();

        // Kiểm tra Tenant đã chuyển sang chế độ tiếp quản lâm thời
        var updatedTenant = await context.Tenants.FindAsync(tenant.Id);
        updatedTenant!.IsInterimManaged.Should().BeTrue();
        updatedTenant.VacantAdminUserId.Should().Be(oldAdmin.Id);
        updatedTenant.InterimManagedByUserId.Should().Be(sysAdminId);
        updatedTenant.InterimStartedAt.Should().Be(_dateTimeProviderMock.Object.UtcNow);

        // Kiểm tra Zero File Transfer: File của phòng ban tuyệt đối không bị di dời
        var unmodifiedFile = await context.FileEntries.FindAsync(file.Id);
        unmodifiedFile!.DepartmentId.Should().Be(dept.Id);
        unmodifiedFile.DriveKind.Should().Be(DriveKind.DepartmentShared);
    }

    [Fact]
    public async Task Handle_InviteNewAdmin_Success_CreatesPendingUserAndInvitationToken()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, tenantAdminRole) = SeedBaseData(context);
        var sysAdminId = Guid.NewGuid();
        _currentUserServiceMock.Setup(s => s.UserId).Returns(sysAdminId);
        _currentUserServiceMock.Setup(s => s.Role).Returns("SystemAdmin");

        var oldAdmin = new User(tenant.Id, null, "admin_retiring@fpt.com", "Retiring", "Admin", null);
        context.Users.Add(oldAdmin);
        context.UserRoles.Add(new UserRole(Guid.NewGuid(), oldAdmin.Id, tenantAdminRole.Id));
        context.SaveChanges();

        var handler = CreateHandler(context);
        var command = new OffboardTenantAdminCommand(
            TenantId: tenant.Id,
            TenantAdminId: oldAdmin.Id,
            Scenario: TenantAdminOffboardScenario.InviteNewTenantAdmin,
            NewAdminEmail: "new_lead@fpt.com",
            NewAdminFirstName: "Hoang",
            NewAdminLastName: "Nguyen",
            NewAdminPhoneNumber: "0999888777",
            Reason: "Bổ nhiệm Giám đốc mới qua thư mời."
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.Scenario.Should().Be(TenantAdminOffboardScenario.InviteNewTenantAdmin);

        // Kiểm tra User mới được tạo
        var newUser = await context.Users
            .Include(u => u.UserRoles)
            .FirstOrDefaultAsync(u => u.Email == "new_lead@fpt.com");

        result.Value.NewTenantAdminId.Should().Be(newUser!.Id);

        newUser.Should().NotBeNull();
        newUser!.TenantId.Should().Be(tenant.Id);
        newUser.EmailConfirmed.Should().BeFalse();
        newUser.UserRoles.Should().Contain(ur => ur.RoleId == tenantAdminRole.Id);

        // Kiểm tra phát hành token qua IInvitationIssuer
        _invitationIssuerMock.Verify(i => i.IssueAsync(
            It.Is<User>(u => u.Id == newUser.Id),
            "TenantAdminInvitation",
            It.IsAny<TimeSpan>(),
            It.IsAny<CancellationToken>()
        ), Times.Once);

        // Kiểm tra gửi Email
        _emailServiceMock.Verify(e => e.SendTenantAdminInvitationAsync(
            "new_lead@fpt.com",
            "Hoang Nguyen",
            tenant.Name,
            "mock_offboard_token_123",
            It.IsAny<CancellationToken>()
        ), Times.Once);

        // Tenant không bị gắn cờ interim
        var updatedTenant = await context.Tenants.FindAsync(tenant.Id);
        updatedTenant!.IsInterimManaged.Should().BeFalse();
    }

    [Fact]
    public async Task Handle_ReassignUnassignedUser_Success_AssignsTenantAndActivatesUser()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, tenantAdminRole) = SeedBaseData(context);
        var sysAdminId = Guid.NewGuid();
        _currentUserServiceMock.Setup(s => s.UserId).Returns(sysAdminId);

        var oldAdmin = new User(tenant.Id, null, "admin_leave@fpt.com", "Old", "Admin", null);
        context.Users.Add(oldAdmin);
        context.UserRoles.Add(new UserRole(Guid.NewGuid(), oldAdmin.Id, tenantAdminRole.Id));

        // User unassigned có sẵn trong hệ thống (ví dụ cựu admin của tổ chức khác hoặc dự bị)
        var poolUser = new User(null, null, "standby_lead@fpt.com", "Standby", "Admin", null)
        {
            IsActive = false
        };
        context.Users.Add(poolUser);
        context.SaveChanges();

        var handler = CreateHandler(context);
        var command = new OffboardTenantAdminCommand(
            TenantId: tenant.Id,
            TenantAdminId: oldAdmin.Id,
            Scenario: TenantAdminOffboardScenario.InviteNewTenantAdmin,
            ReassignedUserId: poolUser.Id,
            Reason: "Điều chuyển quản trị viên sẵn có."
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.NewTenantAdminId.Should().Be(poolUser.Id);

        var reassigned = await context.Users.Include(u => u.UserRoles).FirstOrDefaultAsync(u => u.Id == poolUser.Id);
        reassigned!.TenantId.Should().Be(tenant.Id);
        reassigned.IsActive.Should().BeTrue();
        reassigned.UserRoles.Should().Contain(ur => ur.RoleId == tenantAdminRole.Id);
    }

    [Fact]
    public async Task Handle_SelfOffboard_Fails_ReturnsFailureMessage()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, _) = SeedBaseData(context);
        var sysAdminId = Guid.NewGuid();
        _currentUserServiceMock.Setup(s => s.UserId).Returns(sysAdminId);

        var handler = CreateHandler(context);
        var command = new OffboardTenantAdminCommand(
            TenantId: tenant.Id,
            TenantAdminId: sysAdminId, // cố ý truyền ID của chính mình
            Scenario: TenantAdminOffboardScenario.InterimTakeover
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("Không thể tự vô hiệu hóa tài khoản của chính mình");
    }

    [Fact]
    public async Task Handle_IdorMismatch_Fails_ReturnsFailureMessage()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenantA, tenantAdminRole) = SeedBaseData(context);
        var tenantB = new Tenant(Guid.NewGuid(), "VNG Corp", "VNG", 50L * 1024 * 1024 * 1024);
        context.Tenants.Add(tenantB);

        var adminOfTenantB = new User(tenantB.Id, null, "admin_vng@vng.com", "VNG", "Lead", null);
        context.Users.Add(adminOfTenantB);
        context.UserRoles.Add(new UserRole(Guid.NewGuid(), adminOfTenantB.Id, tenantAdminRole.Id));
        context.SaveChanges();

        _currentUserServiceMock.Setup(s => s.UserId).Returns(Guid.NewGuid());

        var handler = CreateHandler(context);
        var command = new OffboardTenantAdminCommand(
            TenantId: tenantA.Id, // Yêu cầu tác động tenant A nhưng truyền admin của tenant B
            TenantAdminId: adminOfTenantB.Id,
            Scenario: TenantAdminOffboardScenario.InterimTakeover
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("Quản trị viên không thuộc tổ chức được chỉ định");
    }

    [Fact]
    public async Task Handle_AlreadyInactiveAdmin_Fails_ReturnsFailureMessage()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, tenantAdminRole) = SeedBaseData(context);
        _currentUserServiceMock.Setup(s => s.UserId).Returns(Guid.NewGuid());

        var inactiveAdmin = new User(tenant.Id, null, "locked_admin@fpt.com", "Locked", "Admin", null)
        {
            IsActive = false // Đã bị khóa
        };
        context.Users.Add(inactiveAdmin);
        context.UserRoles.Add(new UserRole(Guid.NewGuid(), inactiveAdmin.Id, tenantAdminRole.Id));
        context.SaveChanges();

        var handler = CreateHandler(context);
        var command = new OffboardTenantAdminCommand(
            TenantId: tenant.Id,
            TenantAdminId: inactiveAdmin.Id,
            Scenario: TenantAdminOffboardScenario.InterimTakeover
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("Quản trị viên này đã bị vô hiệu hóa trước đó");
    }

    [Fact]
    public async Task Handle_DuplicateEmailOnInvite_Fails_ReturnsFailureMessage()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, tenantAdminRole) = SeedBaseData(context);
        _currentUserServiceMock.Setup(s => s.UserId).Returns(Guid.NewGuid());

        var oldAdmin = new User(tenant.Id, null, "retire_admin@fpt.com", "Retire", "Admin", null);
        var existingUser = new User(tenant.Id, null, "existing_employee@fpt.com", "Exist", "Emp", null);
        context.Users.AddRange(oldAdmin, existingUser);
        context.UserRoles.Add(new UserRole(Guid.NewGuid(), oldAdmin.Id, tenantAdminRole.Id));
        context.SaveChanges();

        var handler = CreateHandler(context);
        var command = new OffboardTenantAdminCommand(
            TenantId: tenant.Id,
            TenantAdminId: oldAdmin.Id,
            Scenario: TenantAdminOffboardScenario.InviteNewTenantAdmin,
            NewAdminEmail: "existing_employee@fpt.com", // Trùng email
            NewAdminFirstName: "Test",
            NewAdminLastName: "New"
        );

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("đã được đăng ký trong hệ thống");
    }

    [Theory]
    [InlineData("INVITE_NEW_ADMIN", TenantAdminOffboardScenario.InviteNewTenantAdmin)]
    [InlineData("INVITENEWTENANTADMIN", TenantAdminOffboardScenario.InviteNewTenantAdmin)]
    [InlineData("invite", TenantAdminOffboardScenario.InviteNewTenantAdmin)]
    [InlineData("INTERIM_TAKEOVER", TenantAdminOffboardScenario.InterimTakeover)]
    [InlineData("interimtakeover", TenantAdminOffboardScenario.InterimTakeover)]
    [InlineData("TAKEOVER", TenantAdminOffboardScenario.InterimTakeover)]
    [InlineData("", TenantAdminOffboardScenario.InterimTakeover)]
    [InlineData(null, TenantAdminOffboardScenario.InterimTakeover)]
    public void ScenarioRaw_Aliases_ParseAndResolveCorrectly(string? alias, TenantAdminOffboardScenario expected)
    {
        var command = new OffboardTenantAdminCommand(
            TenantId: Guid.NewGuid(),
            TenantAdminId: Guid.NewGuid(),
            ScenarioRaw: alias
        );

        command.ResolvedScenario.Should().Be(expected);
    }

    [Fact]
    public void Validator_ScenarioRaw_InvalidString_FailsValidation()
    {
        var validator = new OffboardTenantAdminCommandValidator();
        var command = new OffboardTenantAdminCommand(
            TenantId: Guid.NewGuid(),
            TenantAdminId: Guid.NewGuid(),
            ScenarioRaw: "COMPLETELY_INVALID_ALIAS"
        );

        var result = validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.PropertyName == "ScenarioRaw" && e.ErrorMessage.Contains("Hình thức chuyển giao quyền quản trị không hợp lệ"));
    }
}
