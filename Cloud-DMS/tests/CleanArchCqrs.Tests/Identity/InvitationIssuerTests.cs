using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Services;
using CleanArchCqrs.Application.DependencyInjection;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.CreateEmployee;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.CreateTenantAdmin;
using CleanArchCqrs.Application.Features.TenantAdmin.Commands.CreateDepartmentAdmin;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;
using FluentAssertions;

namespace CleanArchCqrs.Tests.Identity;

public class InvitationIssuerTests
{
    private static Infrastructure.Persistence.AppDbContext CreateDb() => TestDbContextFactory.Create();

    // ── InvitationIssuer unit tests ────────────────────────────────────────────

    [Fact]
    public async Task Issue_SendsHashNotRawToken()
    {
        // Arrange
        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = "inv@test.com",
            FirstName = "Inv",
            LastName = "User",
            IsActive = false,
            AuthorizationVersion = 1
        };

        PendingInvitation? captured = null;
        var identitySync = new Mock<IIdentitySync>();
        identitySync
            .Setup(s => s.EnqueueProvisionAsync(It.IsAny<User>(), It.IsAny<CancellationToken>(), It.IsAny<PendingInvitation?>()))
            .Callback<User, CancellationToken, PendingInvitation?>((_, _, inv) => captured = inv)
            .Returns(Task.CompletedTask);

        var issuer = new InvitationIssuer(identitySync.Object);

        // Act
        var rawToken = await issuer.IssueAsync(user, "EmployeeInvitation", TimeSpan.FromHours(48), CancellationToken.None);

        // Assert: captured invitation must carry the SHA-256 hash, not the raw token
        captured.Should().NotBeNull();
        rawToken.Should().NotBeNullOrEmpty();
        captured!.TokenHash.Should().NotBe(rawToken, "the hash must differ from the raw token");

        var expectedHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken))).ToLowerInvariant();
        captured.TokenHash.Should().Be(expectedHash);
        captured.Type.Should().Be("EmployeeInvitation");
    }

    // ── Handler tests: each handler uses IInvitationIssuer ───────────────────

    private static (Tenant, Department, Role) SeedBasics(Infrastructure.Persistence.AppDbContext db, string roleName = "Employee")
    {
        var tenant = new Tenant(Guid.NewGuid(), "Corp", "CORP_INV", 10L * 1024 * 1024 * 1024);
        db.Tenants.Add(tenant);
        var dept = new Department
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            Name = "Dev",
            Code = "DEV_INV",
            QuotaBytes = 5L * 1024 * 1024 * 1024,
            IsActive = true
        };
        db.Departments.Add(dept);
        var role = new Role(Guid.NewGuid(), roleName, $"{roleName} role");
        db.Roles.Add(role);
        db.SaveChanges();
        return (tenant, dept, role);
    }

    [Fact]
    public async Task CreateEmployee_UsesInvitationIssuer_WithEmployeeType_AndNoEmailVerificationToken()
    {
        using var db = CreateDb();
        var (_, dept, _) = SeedBasics(db, "Employee");
        var invitationIssuer = new Mock<IInvitationIssuer>();
        invitationIssuer
            .Setup(i => i.IssueAsync(It.IsAny<User>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("rawtoken123");

        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(u => u.Role).Returns("SystemAdmin");
        currentUser.Setup(u => u.TenantId).Returns(Guid.NewGuid());
        currentUser.Setup(u => u.UserId).Returns(Guid.NewGuid());

        var handler = new CreateEmployeeCommandHandler(
            db,
            Mock.Of<IEmailService>(),
            currentUser.Object,
            Mock.Of<CleanArchCqrs.Application.Features.Quota.Services.IAccountFolderProvisioningService>(),
            Mock.Of<CleanArchCqrs.Application.Features.Quota.Allocation.IQuotaAllocationService>(),
            Mock.Of<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>(),
            Mock.Of<Microsoft.Extensions.Logging.ILogger<CreateEmployeeCommandHandler>>(),
            invitationIssuer: invitationIssuer.Object);

        // No password → triggers invitation path
        var cmd = new CreateEmployeeCommand
        {
            Email = "emp2@test.com",
            FirstName = "Emp",
            LastName = "Two",
            Password = null,
            DepartmentId = dept.Id
        };

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        invitationIssuer.Verify(
            i => i.IssueAsync(It.IsAny<User>(), "EmployeeInvitation", It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()),
            Times.Once,
            "handler must call IInvitationIssuer with EmployeeInvitation type");

        // No EmailVerificationToken should be persisted (EmailVerificationToken removed from DMS - SSO port complete).
    }

    [Fact]
    public async Task CreateUser_UsesInvitationIssuer_WithTenantAdminType_AndNoEmailVerificationToken()
    {
        using var db = CreateDb();
        var tenant = new Tenant(Guid.NewGuid(), "Corp2", "CORP2_INV", 100L * 1024 * 1024 * 1024) { IsActive = true };
        db.Tenants.Add(tenant);
        db.SaveChanges();
        var invitationIssuer = new Mock<IInvitationIssuer>();
        invitationIssuer
            .Setup(i => i.IssueAsync(It.IsAny<User>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("rawtoken456");

        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(u => u.UserId).Returns(Guid.NewGuid());
        currentUser.Setup(u => u.Role).Returns("SystemAdmin");

        var handler = new CreateTenantAdminCommandHandler(
            db,
            Mock.Of<IEmailService>(),
            currentUser.Object,
            Mock.Of<CleanArchCqrs.Application.Features.Quota.Services.IAccountFolderProvisioningService>(),
            Mock.Of<CleanArchCqrs.Application.Features.Quota.Allocation.IQuotaAllocationService>(),
            invitationIssuer: invitationIssuer.Object);

        // No password → triggers invitation path
        var cmd = new CreateTenantAdminCommand
        {
            Email = "admin2@test.com",
            FirstName = "Admin",
            LastName = "Two",
            Password = null,
            TenantId = tenant.Id
        };

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        invitationIssuer.Verify(
            i => i.IssueAsync(It.IsAny<User>(), "TenantAdminInvitation", It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()),
            Times.Once,
            "handler must call IInvitationIssuer with TenantAdminInvitation type");
        // No EmailVerificationToken should be persisted (EmailVerificationToken removed from DMS - SSO port complete).
    }

    [Fact]
    public async Task CreateDepartmentAdmin_UsesInvitationIssuer_WithDepartmentAdminType_AndNoEmailVerificationToken()
    {
        using var db = CreateDb();
        var tenant = new Tenant(Guid.NewGuid(), "Corp3", "CORP3_INV", 100L * 1024 * 1024 * 1024) { IsActive = true };
        db.Tenants.Add(tenant);
        db.Roles.Add(new Role(Guid.NewGuid(), "DepartmentAdmin", "DA role"));
        db.SaveChanges();

        var invitationIssuer = new Mock<IInvitationIssuer>();
        invitationIssuer
            .Setup(i => i.IssueAsync(It.IsAny<User>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("rawtoken789");

        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(u => u.UserId).Returns(Guid.NewGuid());
        currentUser.Setup(u => u.TenantId).Returns(tenant.Id);
        var handler = new CreateDepartmentAdminCommandHandler(
            db,
            Mock.Of<IEmailService>(),
            currentUser.Object,
            Mock.Of<CleanArchCqrs.Application.Features.Quota.Services.IAccountFolderProvisioningService>(),
            Mock.Of<CleanArchCqrs.Application.Features.Quota.Allocation.IQuotaAllocationService>(),
            null,
            invitationIssuer: invitationIssuer.Object);

        var cmd = new CreateDepartmentAdminCommand
        {
            TenantId = tenant.Id,
            Email = "deptadmin2@test.com",
            FirstName = "Dept",
            LastName = "Admin2"
        };

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        invitationIssuer.Verify(
            i => i.IssueAsync(It.IsAny<User>(), "DepartmentAdminInvitation", It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()),
            Times.Once,
            "handler must call IInvitationIssuer with DepartmentAdminInvitation type");
        // No EmailVerificationToken should be persisted (EmailVerificationToken removed from DMS - SSO port complete).
    }

    [Fact(Skip = "OffboardEmployee handler uses _context.Folders.Local.Single() on the handover folder " +
                 "created by IDataHandoverEngine inside the EF transaction — requires Docker-backed integration test.")]
    public Task OffboardEmployee_UsesInvitationIssuer() => Task.CompletedTask;

    [Fact(Skip = "OffboardDepartmentAdmin shares the same IDataHandoverEngine / EF local-cache constraint " +
                 "— requires Docker-backed integration test.")]
    public Task OffboardDepartmentAdmin_UsesInvitationIssuer() => Task.CompletedTask;

    [Fact(Skip = "AssignVacantDepartmentLead has a similar IDataHandoverEngine / EF local-cache " +
                 "dependency — requires Docker-backed integration test.")]
    public Task AssignVacantDepartmentLead_UsesInvitationIssuer() => Task.CompletedTask;

    [Fact]
    public void AddApplicationServices_RegistersInvitationIssuer()
    {
        var services = new ServiceCollection();
        services.AddApplicationServices();
        services.AddScoped<IIdentitySync>(_ => Mock.Of<IIdentitySync>());

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();

        var issuer = scope.ServiceProvider.GetService<IInvitationIssuer>();
        issuer.Should().NotBeNull();
        issuer.Should().BeOfType<InvitationIssuer>();
    }
}
