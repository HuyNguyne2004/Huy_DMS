using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Application.Features.TenantAdmin.Commands.CreateDepartmentAdmin;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.TenantAdmin;

public class CreateDepartmentAdminCommandHandlerTests
{
    private readonly Mock<IPasswordHasher> _passwordHasherMock = new();
    private readonly Mock<IEmailService> _emailServiceMock = new();
    private readonly Mock<ICurrentUserService> _currentUserServiceMock = new();
    private readonly Mock<IAccountFolderProvisioningService> _folderProvisioningMock = new();
    private readonly Mock<Microsoft.Extensions.Logging.ILogger<CreateDepartmentAdminCommandHandler>> _loggerMock = new();
    private readonly Mock<CleanArchCqrs.Application.Features.Quota.Allocation.IQuotaAllocationService> _quotaAllocationServiceMock = new();

    private CreateDepartmentAdminCommandHandler CreateHandler(Infrastructure.Persistence.AppDbContext context) =>
        new(context, _emailServiceMock.Object, _currentUserServiceMock.Object, _folderProvisioningMock.Object, _quotaAllocationServiceMock.Object, _loggerMock.Object);

    public CreateDepartmentAdminCommandHandlerTests()
    {
        _passwordHasherMock
            .Setup(p => p.HashPassword(It.IsAny<string>()))
            .Returns("hashed_temporary_password");
    }

    private static (Tenant tenant, Role deptAdminRole) SeedCommonData(Infrastructure.Persistence.AppDbContext context)
    {
        var tenant = new Tenant(Guid.NewGuid(), "Acme Corp", "ACME", 20L * 1024 * 1024 * 1024);
        context.Tenants.Add(tenant);

        var deptAdminRole = new Role(Guid.NewGuid(), "DepartmentAdmin", "Quản trị viên phòng ban");
        context.Roles.Add(deptAdminRole);

        context.SaveChanges();
        return (tenant, deptAdminRole);
    }

    [Fact]
    public async Task Handle_ValidRequest_CreatesUserWithIsActiveTrue_GeneratesInvitationToken_AndSendsEmail()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, _) = SeedCommonData(context);
        var callerTenantAdminId = Guid.NewGuid();
        _currentUserServiceMock.Setup(x => x.UserId).Returns(callerTenantAdminId);

        var handler = CreateHandler(context);

        var command = new CreateDepartmentAdminCommand
        {
            TenantId = tenant.Id,
            DepartmentId = null,
            Email = "lead@acme.com",
            FirstName = "An",
            LastName = "Nguyen",
            StorageQuotaBytes = 5L * 1024 * 1024 * 1024
        };

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value!.Email.Should().Be("lead@acme.com");
        // Invited users are provisioned with IsActive=true so Auth can process acceptance.
        // Auth's Ready=false gate prevents login until the invitation is accepted.
        result.Value.IsActive.Should().BeTrue();

        // Kiểm tra User trong CSDL
        var userInDb = await context.Users
            .Include(u => u.UserRoles).ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.Email == "lead@acme.com");

        userInDb.Should().NotBeNull();
        userInDb!.IsActive.Should().BeTrue();
        userInDb.EmailConfirmed.Should().BeFalse();
        userInDb.UserRoles.Should().Contain(ur => ur.Role.Name == "DepartmentAdmin");
        userInDb.CreatedByUserId.Should().Be(callerTenantAdminId);

        // Kiểm tra Quota
        var quotaInDb = await context.UserStorageQuotas.FirstOrDefaultAsync(q => q.UserId == userInDb.Id);
        quotaInDb.Should().NotBeNull();
        quotaInDb!.QuotaBytes.Should().Be(5L * 1024 * 1024 * 1024);

        // DMS không lưu token; Auth Service sở hữu Invitation

        // Kiểm tra AuditLog
        var auditLogInDb = await context.AuditLogs.FirstOrDefaultAsync(a => a.UserId == userInDb.Id);
        auditLogInDb.Should().NotBeNull();
        auditLogInDb!.Action.Should().Be("InviteDepartmentAdminWithQuota");

        // Kiểm tra Email đã được gửi
        _emailServiceMock.Verify(m => m.SendDepartmentAdminInvitationAsync(
            "lead@acme.com",
            "An Nguyen",
            tenant.Name,
            null,
            It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_ValidRequest_WithPositiveQuota_WritesInitialGrantQuotaHistory_T31()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, _) = SeedCommonData(context);
        var callerTenantAdminId = Guid.NewGuid();
        _currentUserServiceMock.Setup(x => x.UserId).Returns(callerTenantAdminId);

        var handler = CreateHandler(context);

        var command = new CreateDepartmentAdminCommand
        {
            TenantId = tenant.Id,
            DepartmentId = null,
            Email = "lead2@acme.com",
            FirstName = "Binh",
            LastName = "Tran",
            StorageQuotaBytes = 3L * 1024 * 1024 * 1024
        };

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        var userId = result.Value!.Id;

        var histories = await context.QuotaHistories.Where(h => h.AccountId == userId).ToListAsync();
        histories.Should().ContainSingle();
        histories[0].QuotaRequestId.Should().BeNull();
        histories[0].EventType.Should().Be(Domain.Enums.QuotaHistoryEventType.InitialGrant);
        histories[0].OldQuotaBytes.Should().Be(0);
        histories[0].NewQuotaBytes.Should().Be(3L * 1024 * 1024 * 1024);
    }

    [Fact]
    public async Task Handle_ValidRequest_WithZeroQuota_DoesNotWriteQuotaHistory_T31()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, _) = SeedCommonData(context);
        _currentUserServiceMock.Setup(x => x.UserId).Returns(Guid.NewGuid());

        var handler = CreateHandler(context);

        // Self-setup, không chỉ định StorageQuotaBytes và Tenant không còn trống (0 khả dụng) → personalQuotaBytes = 0.
        var zeroTenant = new Tenant(Guid.NewGuid(), "ZeroCorp", "ZERO", 0L);
        context.Tenants.Add(zeroTenant);
        await context.SaveChangesAsync();

        var command = new CreateDepartmentAdminCommand
        {
            TenantId = zeroTenant.Id,
            DepartmentId = null,
            Email = "lead3@acme.com",
            FirstName = "Chi",
            LastName = "Le",
            StorageQuotaBytes = null
        };

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        var userId = result.Value!.Id;

        var histories = await context.QuotaHistories.Where(h => h.AccountId == userId).ToListAsync();
        histories.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_SoftDeletedUserExists_ReactivatesExistingUserWithSameId()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, _) = SeedCommonData(context);

        // Tạo sẵn user đã bị vô hiệu hóa (IsActive = false)
        var oldUser = new User
        {
            Id = Guid.NewGuid(),
            Email = "lead@acme.com",
            FirstName = "Old",
            LastName = "User",
            TenantId = tenant.Id,
            IsActive = false
        };
        context.Users.Add(oldUser);
        await context.SaveChangesAsync();

        var handler = CreateHandler(context);

        var command = new CreateDepartmentAdminCommand
        {
            TenantId = tenant.Id,
            DepartmentId = null,
            Email = "lead@acme.com",
            FirstName = "New",
            LastName = "Admin",
            StorageQuotaBytes = 2L * 1024 * 1024 * 1024
        };

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();

        // Kiểm tra tài khoản cũ được tái sử dụng danh tính (Reactivation), giữ nguyên Id và Email
        var reactivatedUser = await context.Users.FirstOrDefaultAsync(u => u.Id == oldUser.Id);
        reactivatedUser.Should().NotBeNull();
        reactivatedUser!.Email.Should().Be("lead@acme.com");
        reactivatedUser.FirstName.Should().Be("New");
        reactivatedUser.LastName.Should().Be("Admin");
        reactivatedUser.IsActive.Should().BeTrue();

        // Đảm bảo chỉ có duy nhất 1 bản ghi User với email này (không sinh bản ghi rác)
        var usersWithEmail = await context.Users.Where(u => u.Email == "lead@acme.com").ToListAsync();
        usersWithEmail.Should().HaveCount(1);
        usersWithEmail[0].Id.Should().Be(oldUser.Id);

        // DMS không lưu token; Auth Service sở hữu Invitation
    }

    [Fact]
    public async Task Handle_ActiveUserExists_ReturnsDuplicateEmailError()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, _) = SeedCommonData(context);

        // User đang hoạt động (IsActive = true)
        var activeUser = new User
        {
            Id = Guid.NewGuid(),
            Email = "active@acme.com",
            FirstName = "Active",
            LastName = "User",
            TenantId = tenant.Id,
            IsActive = true
        };
        context.Users.Add(activeUser);
        await context.SaveChangesAsync();

        var handler = CreateHandler(context);

        var command = new CreateDepartmentAdminCommand
        {
            TenantId = tenant.Id,
            DepartmentId = null,
            Email = "active@acme.com",
            FirstName = "New",
            LastName = "Admin"
        };

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("Email 'active@acme.com' đã tồn tại trong hệ thống.");

        _emailServiceMock.Verify(m => m.SendDepartmentAdminInvitationAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_DepartmentAlreadyHasAdmin_ReturnsError()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, deptAdminRole) = SeedCommonData(context);

        var department = new Department
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            Name = "Kỹ thuật",
            Code = "TECH",
            QuotaBytes = 10L * 1024 * 1024 * 1024,
            IsActive = true
        };
        context.Departments.Add(department);

        var existingAdmin = new User
        {
            Id = Guid.NewGuid(),
            Email = "tech.lead@acme.com",
            FirstName = "Tech",
            LastName = "Lead",
            TenantId = tenant.Id,
            DepartmentId = department.Id,
            IsActive = true
        };
        existingAdmin.UserRoles.Add(new UserRole
        {
            Id = Guid.NewGuid(),
            UserId = existingAdmin.Id,
            RoleId = deptAdminRole.Id,
            User = existingAdmin,
            Role = deptAdminRole
        });
        context.Users.Add(existingAdmin);
        await context.SaveChangesAsync();

        var handler = CreateHandler(context);

        var command = new CreateDepartmentAdminCommand
        {
            TenantId = tenant.Id,
            DepartmentId = department.Id,
            Email = "another.lead@acme.com",
            FirstName = "Another",
            LastName = "Lead"
        };

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("hiện đã có Trưởng phòng quản lý");
    }

    [Fact]
    public async Task Handle_QuotaExceedsAvailableInTenant_ReturnsError()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, _) = SeedCommonData(context); // Quota 20 GB

        // Tạo phòng ban chiếm 18 GB
        var dept = new Department
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            Name = "Kinh doanh",
            Code = "BIZ",
            QuotaBytes = 18L * 1024 * 1024 * 1024,
            IsActive = true
        };
        context.Departments.Add(dept);
        await context.SaveChangesAsync();

        var handler = CreateHandler(context);

        // Yêu cầu cấp 5 GB (trong khi tenant chỉ còn 2 GB trống)
        var command = new CreateDepartmentAdminCommand
        {
            TenantId = tenant.Id,
            DepartmentId = null,
            Email = "biz.lead@acme.com",
            FirstName = "Biz",
            LastName = "Lead",
            StorageQuotaBytes = 5L * 1024 * 1024 * 1024
        };

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("vượt quá dung lượng khả dụng của Tổ chức");
    }

    [Fact]
    public async Task Handle_EmailServiceFails_DoesNotRollbackUserCreation()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, _) = SeedCommonData(context);

        // Giả lập SMTP bị lỗi
        _emailServiceMock
            .Setup(m => m.SendDepartmentAdminInvitationAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new System.Net.Mail.SmtpException("SMTP offline"));

        var handler = CreateHandler(context);

        var command = new CreateDepartmentAdminCommand
        {
            TenantId = tenant.Id,
            DepartmentId = null,
            Email = "lead@acme.com",
            FirstName = "An",
            LastName = "Nguyen"
        };

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert - Handler vẫn trả về thành công vì lỗi email không được làm hỏng DB transaction
        result.IsSuccess.Should().BeTrue();

        var userInDb = await context.Users.FirstOrDefaultAsync(u => u.Email == "lead@acme.com");
        userInDb.Should().NotBeNull();
        userInDb!.IsActive.Should().BeTrue(); // Invited users are provisioned with IsActive=true

        // DMS không lưu token; Auth Service sở hữu Invitation
    }

    [Fact]
    public async Task Handle_SelfSetupWithoutStorageQuota_DefaultsToZeroBytes()
    {
        // Arrange (T003: Khi không truyền StorageQuotaBytes trong Self-setup, quota cá nhân mặc định là 0L)
        using var context = TestDbContextFactory.Create();
        var (tenant, _) = SeedCommonData(context);

        var handler = CreateHandler(context);

        var command = new CreateDepartmentAdminCommand
        {
            TenantId = tenant.Id,
            DepartmentId = null,
            Email = "zeroquota.lead@acme.com",
            FirstName = "Zero",
            LastName = "Quota",
            StorageQuotaBytes = null // Không chỉ định quota
        };

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();

        var userInDb = await context.Users.FirstOrDefaultAsync(u => u.Email == "zeroquota.lead@acme.com");
        userInDb.Should().NotBeNull();

        var quotaInDb = await context.UserStorageQuotas.FirstOrDefaultAsync(q => q.UserId == userInDb!.Id);
        quotaInDb.Should().NotBeNull();
        quotaInDb!.QuotaBytes.Should().Be(0L, "Trưởng phòng tự thiết lập phòng ban khi chưa chỉ định quota phải có QuotaBytes = 0L");
    }

    [Fact]
    public async Task Handle_DepartmentAlreadyHasAdmin_ReturnsFailure()
    {
        // Arrange (T005: Phòng ban đã có DepartmentAdmin thì chặn không cho tạo thêm)
        using var context = TestDbContextFactory.Create();
        var (tenant, deptAdminRole) = SeedCommonData(context);

        var dept = new Department(Guid.NewGuid(), tenant.Id, "Phòng Kỹ Thuật", "KYTHUAT")
        {
            QuotaBytes = 10L * 1024 * 1024 * 1024
        };
        context.Departments.Add(dept);

        var existingAdmin = new User
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            Email = "admin1@acme.com",
            FirstName = "Admin",
            LastName = "Một",
            IsActive = true
        };
        existingAdmin.UserRoles.Add(new UserRole { UserId = existingAdmin.Id, RoleId = deptAdminRole.Id });
        context.Users.Add(existingAdmin);
        await context.SaveChangesAsync();

        var handler = CreateHandler(context);

        var command = new CreateDepartmentAdminCommand
        {
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            Email = "admin2@acme.com",
            FirstName = "Admin",
            LastName = "Hai"
        };

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("hiện đã có Trưởng phòng quản lý");
    }

    [Fact]
    public async Task Handle_WithDepartmentId_CallsFolderProvisioning()
    {
        // Arrange: khi tạo DepartmentAdmin gắn ngay vào phòng ban, handler phải gọi
        // IAccountFolderProvisioningService.ProvisionAsync cho tài khoản vừa tạo (T-34).
        using var context = TestDbContextFactory.Create();
        var (tenant, _) = SeedCommonData(context);

        var department = new Department
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            Name = "Phòng IT",
            Code = "IT",
            QuotaBytes = 10L * 1024 * 1024 * 1024,
            IsActive = true
        };
        context.Departments.Add(department);
        await context.SaveChangesAsync();

        var handler = CreateHandler(context);

        var command = new CreateDepartmentAdminCommand
        {
            TenantId = tenant.Id,
            DepartmentId = department.Id,
            Email = "tuan.le@acme.com",
            FirstName = "Tuan",
            LastName = "Le",
            StorageQuotaBytes = 2L * 1024 * 1024 * 1024
        };

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();

        var userInDb = await context.Users.FirstOrDefaultAsync(u => u.Email == "tuan.le@acme.com");
        userInDb.Should().NotBeNull();

        _folderProvisioningMock.Verify(
            f => f.ProvisionAsync(userInDb!.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_WithDepartmentId_AndStorageQuota_CallsQuotaAllocationService_AndWritesQuotaHistory()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var (tenant, _) = SeedCommonData(context);

        var department = new Department
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            Name = "IT Department",
            Code = "KT",
            QuotaBytes = 20L * 1024 * 1024 * 1024,
            IsActive = true
        };
        context.Departments.Add(department);
        await context.SaveChangesAsync();

        var handler = CreateHandler(context);
        const long quotaBytes = 3L * 1024 * 1024 * 1024; // 3 GB

        var command = new CreateDepartmentAdminCommand
        {
            TenantId = tenant.Id,
            DepartmentId = department.Id,
            Email = "lead.kt@acme.com",
            FirstName = "Minh",
            LastName = "Tran",
            StorageQuotaBytes = quotaBytes
        };

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();

        var userInDb = await context.Users.FirstOrDefaultAsync(u => u.Email == "lead.kt@acme.com");
        userInDb.Should().NotBeNull();

        // EARS-02: Gá»i QuotaAllocationService Ä‘á»ƒ táº¡o báº£n ghi phÃ¢n bá»• cho user
        _quotaAllocationServiceMock.Verify(
            s => s.GrantAsync(
                CleanArchCqrs.Domain.Enums.QuotaOwnerKind.User,
                userInDb!.Id,
                quotaBytes,
                null,
                It.IsAny<CancellationToken>()),
            Times.Once);

        // EARS-02: Ghi log QuotaHistory
        var history = await context.QuotaHistories.FirstOrDefaultAsync(h => h.AccountId == userInDb!.Id);
        history.Should().NotBeNull();
        history!.NewQuotaBytes.Should().Be(quotaBytes);
        history.EventType.Should().Be(CleanArchCqrs.Domain.Enums.QuotaHistoryEventType.InitialGrant);
        history.Note.Should().Contain("quota");
    }
}
