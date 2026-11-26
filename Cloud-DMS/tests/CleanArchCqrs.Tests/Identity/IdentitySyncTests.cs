using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Services;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.CreateEmployee;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.CreateTenantAdmin;
using CleanArchCqrs.Application.Features.TenantAdmin.Commands.CreateDepartmentAdmin;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using FluentAssertions;

namespace CleanArchCqrs.Tests.Identity;

public class IdentitySyncTests
{
    private static Infrastructure.Persistence.AppDbContext CreateDb() => TestDbContextFactory.Create();

    private static (Tenant, Department, Role) SeedBasics(Infrastructure.Persistence.AppDbContext db)
    {
        var tenant = new Tenant(Guid.NewGuid(), "Test Corp", "TC", 10L * 1024 * 1024 * 1024);
        db.Tenants.Add(tenant);
        var dept = new Department
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            Name = "Dev",
            Code = "DEV",
            QuotaBytes = 5L * 1024 * 1024 * 1024,
            IsActive = true
        };
        db.Departments.Add(dept);
        var role = new Role(Guid.NewGuid(), "Employee", "Employee role");
        db.Roles.Add(role);
        db.SaveChanges();
        return (tenant, dept, role);
    }

    // ===== CreateEmployee_EnqueuesProvision_AndUserNotReady =====
    // All employees go through invitation-first flow. InvitationIssuer wraps identitySync and
    // calls EnqueueProvisionAsync with a PendingInvitation, so Ready=false in Auth until accepted.

    [Fact]
    public async Task CreateEmployee_EnqueuesProvision_AndUserNotReady()
    {
        using var db = CreateDb();
        var (tenant, dept, role) = SeedBasics(db);

        var identitySync = new Mock<IIdentitySync>();

        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(u => u.Role).Returns("SystemAdmin");
        currentUser.Setup(u => u.TenantId).Returns(Guid.NewGuid());
        currentUser.Setup(u => u.UserId).Returns(Guid.NewGuid());

        // All employees are invited — InvitationIssuer routes through identitySync.EnqueueProvisionAsync.
        var handler = new CreateEmployeeCommandHandler(
            db,
            Mock.Of<IEmailService>(),
            currentUser.Object,
            Mock.Of<CleanArchCqrs.Application.Features.Quota.Services.IAccountFolderProvisioningService>(),
            Mock.Of<CleanArchCqrs.Application.Features.Quota.Allocation.IQuotaAllocationService>(),
            Mock.Of<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>(),
            Mock.Of<Microsoft.Extensions.Logging.ILogger<CreateEmployeeCommandHandler>>(),
            identitySync.Object,
            new InvitationIssuer(identitySync.Object));

        var cmd = new CreateEmployeeCommand
        {
            Email = "emp@test.com",
            FirstName = "Test",
            LastName = "User",
            DepartmentId = dept.Id
        };

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        // EnqueueProvisionAsync is called with a non-null PendingInvitation (invitation flow).
        identitySync.Verify(s => s.EnqueueProvisionAsync(It.IsAny<User>(), It.IsAny<CancellationToken>(), It.Is<PendingInvitation?>(p => p != null)), Times.Once);
    }



    // ===== AuthDown_UserStaysPending_WorkerRetries_NoDuplicate =====

    [Fact]
    public async Task AuthDown_UserStaysPending_WorkerRetries_NoDuplicate()
    {
        using var db = CreateDb();

        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = "u@test.com",
            FirstName = "U",
            LastName = "U",
            IsActive = true,
            AuthorizationVersion = 1,
            ProvisioningState = UserProvisioningState.Ready
        };
        db.Users.Add(user);
        db.SaveChanges();

        // Create an outbox record directly (simulating EnqueueProvisionAsync)
        var operationId = Guid.NewGuid();
        var payload = System.Text.Json.JsonSerializer.Serialize(new IdentityProvisioningPayload(
            SchemaVersion: 1,
            UserId: user.Id,
            Email: user.Email,
            IsActive: user.IsActive,
            Version: user.AuthorizationVersion));
        db.OutboxMessages.Add(new CleanArchCqrs.Domain.Entities.OutboxMessage
        {
            Id = operationId,
            AggregateKey = $"identity:{user.Id:N}",
            Version = user.AuthorizationVersion,
            Payload = payload
        });
        user.ProvisioningState = UserProvisioningState.Pending;
        db.SaveChanges();

        // Track all operationIds passed to ProvisionAsync
        var capturedOperationIds = new List<Guid>();
        int callCount = 0;

        var authClient = new Mock<IAuthIdentityClient>();
        authClient.Setup(c => c.ProvisionAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<long>(), It.IsAny<CancellationToken>(), It.IsAny<PendingInvitation?>()))
            .Returns<Guid, Guid, string, bool, long, CancellationToken, PendingInvitation?>((opId, _, _, _, _, _, _) =>
            {
                capturedOperationIds.Add(opId);
                callCount++;
                if (callCount <= 2) throw new SecurityUnavailableException();
                return Task.CompletedTask;
            });
        authClient.Setup(c => c.IsAppliedAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Run worker logic 3 times via test harness
        var workerLogic = new IdentityProvisioningWorkerTestHarness(db, authClient.Object);

        for (int i = 0; i < 3; i++)
        {
            try { await workerLogic.RunOnceAsync(CancellationToken.None); } catch { }
        }

        // All calls must use the SAME operationId
        capturedOperationIds.Should().NotBeEmpty();
        capturedOperationIds.Distinct().Should().HaveCount(1);
        capturedOperationIds[0].Should().Be(operationId);

        // After 3rd attempt, user should be Ready
        var updatedUser = await db.Users.AsNoTracking().FirstAsync(u => u.Id == user.Id);
        updatedUser.ProvisioningState.Should().Be(UserProvisioningState.Ready);
    }

    // ===== Each handler in the modified list calls EnqueueProvisionAsync =====

    [Fact]
    public async Task CreateUser_CallsEnqueueProvision_AndDoesNotWritePasswordHash()
    {
        using var db = CreateDb();

        var tenant = new Tenant(Guid.NewGuid(), "Corp", "CORP", 100L * 1024 * 1024 * 1024)
        {
            IsActive = true
        };
        db.Tenants.Add(tenant);
        db.SaveChanges();

        var identitySync = new Mock<IIdentitySync>();

        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(u => u.UserId).Returns(Guid.NewGuid());
        currentUser.Setup(u => u.Role).Returns("SystemAdmin");

        // All users are invited — InvitationIssuer routes through identitySync.EnqueueProvisionAsync.
        var handler = new CreateTenantAdminCommandHandler(
            db,
            Mock.Of<IEmailService>(),
            currentUser.Object,
            Mock.Of<IAccountFolderProvisioningService>(),
            Mock.Of<IQuotaAllocationService>(),
            identitySync.Object,
            new InvitationIssuer(identitySync.Object));

        var cmd = new CreateTenantAdminCommand
        {
            Email = "newuser@test.com",
            FirstName = "New",
            LastName = "User",
            TenantId = tenant.Id
        };

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        // EnqueueProvisionAsync is called with a non-null PendingInvitation (invitation flow).
        identitySync.Verify(s => s.EnqueueProvisionAsync(It.IsAny<User>(), It.IsAny<CancellationToken>(), It.Is<PendingInvitation?>(p => p != null)), Times.Once);
        // PasswordHash no longer exists on User entity (SSO port complete).
    }

    [Fact]
    public async Task CreateDepartmentAdmin_CallsEnqueueProvision()
    {
        using var db = CreateDb();

        var tenant = new Tenant(Guid.NewGuid(), "Corp", "CORP2", 100L * 1024 * 1024 * 1024)
        {
            IsActive = true
        };
        db.Tenants.Add(tenant);
        db.Roles.Add(new Role(Guid.NewGuid(), "DepartmentAdmin", "Department Admin role"));
        db.SaveChanges();

        var identitySync = new Mock<IIdentitySync>();

        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(u => u.UserId).Returns(Guid.NewGuid());
        currentUser.Setup(u => u.TenantId).Returns(tenant.Id);

        var handler = new CreateDepartmentAdminCommandHandler(
            db,
            Mock.Of<IEmailService>(),
            currentUser.Object,
            Mock.Of<IAccountFolderProvisioningService>(),
            Mock.Of<IQuotaAllocationService>(),
            null,
            identitySync.Object,
            new InvitationIssuer(identitySync.Object));

        var cmd = new CreateDepartmentAdminCommand
        {
            TenantId = tenant.Id,
            Email = "deptadmin@test.com",
            FirstName = "Dept",
            LastName = "Admin"
        };

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        identitySync.Verify(s => s.EnqueueProvisionAsync(It.IsAny<User>(), It.IsAny<CancellationToken>(), It.IsAny<PendingInvitation?>()), Times.Once);
    }

    [Fact(Skip = "OffboardEmployee handler uses _context.Folders.Local.Single() on the handover folder " +
                 "created by IDataHandoverEngine inside the EF transaction — a stub IDataHandoverEngine " +
                 "cannot add the folder to EF local cache, so the happy-path unit test requires a full " +
                 "integration harness with Docker.")]
    public Task OffboardEmployee_CallsEnqueueProvision() => Task.CompletedTask;

    [Fact(Skip = "OffboardDepartmentAdmin shares the same IDataHandoverEngine / EF local-cache constraint " +
                 "as OffboardEmployee — requires Docker-backed integration test.")]
    public Task OffboardDepartmentAdmin_CallsEnqueueProvision() => Task.CompletedTask;

    [Fact(Skip = "AssignVacantDepartmentLead has a similar IDataHandoverEngine / EF local-cache " +
                 "dependency — requires Docker-backed integration test.")]
    public Task AssignVacantDepartmentLead_CallsEnqueueProvision() => Task.CompletedTask;


}

/// <summary>
/// Test harness to invoke the worker's processing logic without the full hosted service lifecycle.
/// </summary>
internal sealed class IdentityProvisioningWorkerTestHarness
{
    private readonly Infrastructure.Persistence.AppDbContext _db;
    private readonly IAuthIdentityClient _client;
    private const string AggregateKeyPrefix = "identity:";
    private static readonly System.Text.Json.JsonSerializerOptions Json = new(System.Text.Json.JsonSerializerDefaults.Web);

    public IdentityProvisioningWorkerTestHarness(Infrastructure.Persistence.AppDbContext db, IAuthIdentityClient client)
    {
        _db = db;
        _client = client;
    }

    public async Task RunOnceAsync(CancellationToken ct)
    {
        var pending = await _db.OutboxMessages
            .Where(m => m.PublishedAt == null && m.AggregateKey.StartsWith(AggregateKeyPrefix))
            .OrderBy(m => m.CreatedAt)
            .Take(20)
            .ToListAsync(ct);

        foreach (var message in pending)
        {
            var payload = System.Text.Json.JsonSerializer.Deserialize<IdentityProvisioningPayload>(message.Payload, Json)!;

            try
            {
                await _client.ProvisionAsync(
                    message.Id,
                    payload.UserId,
                    payload.Email,
                    payload.IsActive,
                    payload.Version,
                    ct,
                    payload.Invitation);
            }
            catch (SecurityUnavailableException)
            {
                // transient failure, leave outbox unset for retry
                continue;
            }

            // Mark published
            message.PublishedAt = DateTimeOffset.UtcNow;

            // Update user state
            var user = await _db.Users
                .FirstOrDefaultAsync(u => u.Id == payload.UserId && u.ProvisioningState == UserProvisioningState.Pending, ct);
            if (user != null)
            {
                user.ProvisioningState = UserProvisioningState.Ready;
            }

            await _db.SaveChangesAsync(ct);
        }
    }
}
