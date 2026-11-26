using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Services;
using CleanArchCqrs.Application.Features.Invitations.Commands.CancelInvitation;
using CleanArchCqrs.Application.Features.Invitations.Commands.ResendInvitation;
using CleanArchCqrs.Application.Features.Invitations.Common;
using CleanArchCqrs.Application.Features.Invitations.Queries.GetPendingInvitations;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.EntityFrameworkCore;
using Moq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace CleanArchCqrs.Tests.Invitations;

public class InvitationLifecycleTests
{
    private readonly Mock<ICurrentUserService> _currentUserMock = new();
    private readonly Mock<IEmailService> _emailServiceMock = new();
    private readonly Mock<IInvitationIssuer> _invitationIssuerMock = new();

    public InvitationLifecycleTests()
    {
        _invitationIssuerMock
            .Setup(i => i.IssueAsync(It.IsAny<User>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("valid_test_token_48h");
    }

    [Fact]
    public void ScopeGuard_SystemAdmin_CanManageAnyUser()
    {
        var sysAdminId = Guid.NewGuid();
        _currentUserMock.Setup(u => u.IsAuthenticated).Returns(true);
        _currentUserMock.Setup(u => u.UserId).Returns(sysAdminId);
        _currentUserMock.Setup(u => u.Role).Returns("SystemAdmin");

        var target = new User(Guid.NewGuid(), Guid.NewGuid(), "target@example.com", "John", "Doe", null)
        {
            CreatedByUserId = Guid.NewGuid()
        };

        var result = InvitationScopeGuard.ValidateScope(_currentUserMock.Object, target, "TenantAdmin");
        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void ScopeGuard_TenantAdmin_CrossTenant_IsForbidden()
    {
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        _currentUserMock.Setup(u => u.IsAuthenticated).Returns(true);
        _currentUserMock.Setup(u => u.UserId).Returns(Guid.NewGuid());
        _currentUserMock.Setup(u => u.Role).Returns("TenantAdmin");
        _currentUserMock.Setup(u => u.TenantId).Returns(tenantA);

        var target = new User(tenantB, Guid.NewGuid(), "target@example.com", "John", "Doe", null);

        var result = InvitationScopeGuard.ValidateScope(_currentUserMock.Object, target, "Employee");
        result.IsFailure.Should().BeTrue();
        result.Error.Should().Contain("nội bộ tổ chức");
    }

    [Fact]
    public void ScopeGuard_DepartmentAdmin_CrossDepartment_IsForbidden()
    {
        var tenantId = Guid.NewGuid();
        var deptA = Guid.NewGuid();
        var deptB = Guid.NewGuid();
        _currentUserMock.Setup(u => u.IsAuthenticated).Returns(true);
        _currentUserMock.Setup(u => u.UserId).Returns(Guid.NewGuid());
        _currentUserMock.Setup(u => u.Role).Returns("DepartmentAdmin");
        _currentUserMock.Setup(u => u.TenantId).Returns(tenantId);
        _currentUserMock.Setup(u => u.DepartmentId).Returns(deptA);

        var target = new User(tenantId, deptB, "target@example.com", "John", "Doe", null);

        var result = InvitationScopeGuard.ValidateScope(_currentUserMock.Object, target, "Employee");
        result.IsFailure.Should().BeTrue();
        result.Error.Should().Contain("phòng ban của mình");
    }

    [Fact]
    public void ScopeGuard_Originator_CanManageOwnInvitation()
    {
        var callerId = Guid.NewGuid();
        _currentUserMock.Setup(u => u.IsAuthenticated).Returns(true);
        _currentUserMock.Setup(u => u.UserId).Returns(callerId);
        _currentUserMock.Setup(u => u.Role).Returns("DepartmentAdmin");
        _currentUserMock.Setup(u => u.TenantId).Returns(Guid.NewGuid());
        _currentUserMock.Setup(u => u.DepartmentId).Returns(Guid.NewGuid());

        var target = new User(Guid.NewGuid(), Guid.NewGuid(), "target@example.com", "John", "Doe", null)
        {
            CreatedByUserId = callerId // Caller is originator
        };

        var result = InvitationScopeGuard.ValidateScope(_currentUserMock.Object, target, "Employee");
        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task ResendInvitation_AlreadyActiveUser_Fails()
    {
        using var context = TestDbContextFactory.Create();
        var user = new User(Guid.NewGuid(), null, "active@example.com", "A", "U", null)
        {
            EmailConfirmed = true,
            IsActive = true
        };
        context.Users.Add(user);
        await context.SaveChangesAsync();

        _currentUserMock.Setup(u => u.IsAuthenticated).Returns(true);
        _currentUserMock.Setup(u => u.UserId).Returns(Guid.NewGuid());
        _currentUserMock.Setup(u => u.Role).Returns("SystemAdmin");

        var handler = new ResendInvitationCommandHandler(
            context,
            _currentUserMock.Object,
            _emailServiceMock.Object,
            NullLogger<ResendInvitationCommandHandler>.Instance,
            _invitationIssuerMock.Object);

        var result = await handler.Handle(new ResendInvitationCommand(user.Id), CancellationToken.None);
        result.IsFailure.Should().BeTrue();
        result.Error.Should().Contain("kích hoạt thành công");
    }

    [Fact]
    public async Task ResendInvitation_RateLimitUnder120s_Fails()
    {
        using var context = TestDbContextFactory.Create();
        var user = new User(Guid.NewGuid(), null, "pending@example.com", "P", "U", null)
        {
            EmailConfirmed = false,
            IsActive = false,
            CreatedAt = DateTime.UtcNow.AddSeconds(-30) // Only 30s ago
        };
        context.Users.Add(user);
        await context.SaveChangesAsync();

        _currentUserMock.Setup(u => u.IsAuthenticated).Returns(true);
        _currentUserMock.Setup(u => u.UserId).Returns(Guid.NewGuid());
        _currentUserMock.Setup(u => u.Role).Returns("SystemAdmin");

        var handler = new ResendInvitationCommandHandler(
            context,
            _currentUserMock.Object,
            _emailServiceMock.Object,
            NullLogger<ResendInvitationCommandHandler>.Instance,
            _invitationIssuerMock.Object);

        var result = await handler.Handle(new ResendInvitationCommand(user.Id), CancellationToken.None);
        result.IsFailure.Should().BeTrue();
        result.Error.Should().Contain("ít nhất 2 phút");
    }

    [Fact]
    public async Task ResendInvitation_ValidRequest_SucceedsAndDispatchesEmail()
    {
        using var context = TestDbContextFactory.Create();
        var user = new User(Guid.NewGuid(), null, "pending@example.com", "P", "U", null)
        {
            EmailConfirmed = false,
            IsActive = false
        };
        context.Users.Add(user);
        await context.SaveChangesAsync();
        // Set CreatedAt in the past after initial save to bypass UpdateAuditableEntities
        context.Entry(user).Property(u => u.CreatedAt).CurrentValue = DateTime.UtcNow.AddMinutes(-5);

        _currentUserMock.Setup(u => u.IsAuthenticated).Returns(true);
        _currentUserMock.Setup(u => u.UserId).Returns(Guid.NewGuid());
        _currentUserMock.Setup(u => u.Role).Returns("SystemAdmin");

        var handler = new ResendInvitationCommandHandler(
            context,
            _currentUserMock.Object,
            _emailServiceMock.Object,
            NullLogger<ResendInvitationCommandHandler>.Instance,
            _invitationIssuerMock.Object,
            CreateCommittingCoordinator(context).Object);

        var result = await handler.Handle(new ResendInvitationCommand(user.Id), CancellationToken.None);
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value!.Email.Should().Be(user.Email);

        // Verify audit log
        context.AuditLogs.Any(a => a.EntityId == user.Id && a.Action == "RESEND_INVITATION").Should().BeTrue();
    }

    // These are application/coordinator contract regressions, not a substitute for
    // running the existing MySQL/Redis publishers in a runtime integration test.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ResendInvitation_CoordinatesCorrectScopeAndCaller_BeforeSendingEmail(bool tenantScoped)
    {
        using var context = TestDbContextFactory.Create();
        var user = await SeedResendUserAsync(context, tenantScoped ? Guid.NewGuid() : null);
        var caller = SetSystemAdminCaller();
        var committed = false;
        MutationRequest? mutation = null;
        var coordinator = CreateCommittingCoordinator(context, (request, initiatedBy) =>
        {
            mutation = request;
            initiatedBy.Should().Be(caller);
            committed = true;
        });
        var issuer = new InvitationIssuer(new IdentitySync(context, new Mock<IAuthIdentityClient>().Object));
        _emailServiceMock.Setup(x => x.SendUserActivationEmailAsync(
                user.Email, user.FullName, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback(() =>
            {
                committed.Should().BeTrue("email must follow the coordinator commit");
                context.AuditLogs.AsNoTracking().Count(a => a.EntityId == user.Id).Should().Be(1);
                context.OutboxMessages.AsNoTracking().Single().Version.Should().Be(2);
            })
            .Returns(Task.CompletedTask);

        var handler = new ResendInvitationCommandHandler(context, _currentUserMock.Object,
            _emailServiceMock.Object, NullLogger<ResendInvitationCommandHandler>.Instance,
            issuer, coordinator.Object);

        var result = await handler.Handle(new ResendInvitationCommand(user.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        mutation.Should().NotBeNull();
        mutation!.ScopeKey.Should().Be(tenantScoped ? $"tenant:{user.TenantId}" : "global");
        mutation.IdempotencyKey.Should().HaveLength(64);
        mutation.PayloadHash.Should().Be(mutation.IdempotencyKey);
        user.AuthorizationVersion.Should().Be(2);
        user.ProvisioningState.Should().Be(UserProvisioningState.Pending);
        _emailServiceMock.Verify(x => x.SendUserActivationEmailAsync(
            user.Email, user.FullName, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ResendInvitation_RepeatedResends_KeepIdentityAndCoordinatedUserVersionsAligned()
    {
        using var context = TestDbContextFactory.Create();
        var user = await SeedResendUserAsync(context, Guid.NewGuid());
        SetSystemAdminCaller();
        var coordinatedVersions = new List<long>();
        var coordinator = CreateCommittingCoordinator(context, (_, _) =>
            coordinatedVersions.Add(user.AuthorizationVersion));
        var issuer = new InvitationIssuer(new IdentitySync(context, new Mock<IAuthIdentityClient>().Object));
        var handler = new ResendInvitationCommandHandler(context, _currentUserMock.Object,
            _emailServiceMock.Object, NullLogger<ResendInvitationCommandHandler>.Instance,
            issuer, coordinator.Object);

        (await handler.Handle(new ResendInvitationCommand(user.Id), CancellationToken.None)).IsSuccess.Should().BeTrue();
        var firstAudit = await context.AuditLogs.SingleAsync(a => a.EntityId == user.Id);
        firstAudit.CreatedAt = DateTime.UtcNow.AddMinutes(-3);
        await context.SaveChangesAsync();
        (await handler.Handle(new ResendInvitationCommand(user.Id), CancellationToken.None)).IsSuccess.Should().BeTrue();

        coordinatedVersions.Should().Equal(2, 3);
        var versions = await context.OutboxMessages.AsNoTracking()
            .Where(x => x.AggregateKey == $"identity:{user.Id:N}")
            .OrderBy(x => x.Version).Select(x => x.Version).ToListAsync();
        versions.Should().Equal(coordinatedVersions);
        (await context.Users.AsNoTracking().SingleAsync(x => x.Id == user.Id)).AuthorizationVersion.Should().Be(3);
        context.AuditLogs.Count(a => a.EntityId == user.Id).Should().Be(2);
    }

    [Fact]
    public async Task ResendInvitation_FailedCoordination_DoesNotIssuePersistOrSend()
    {
        using var context = TestDbContextFactory.Create();
        var user = await SeedResendUserAsync(context, Guid.NewGuid());
        SetSystemAdminCaller();
        var coordinator = new Mock<IAuthorizationMutationCoordinator>();
        coordinator.Setup(x => x.ExecuteAsync(It.IsAny<MutationRequest>(), It.IsAny<Guid>(),
                It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new SecurityUnavailableException());
        var handler = new ResendInvitationCommandHandler(context, _currentUserMock.Object,
            _emailServiceMock.Object, NullLogger<ResendInvitationCommandHandler>.Instance,
            _invitationIssuerMock.Object, coordinator.Object);

        await Assert.ThrowsAsync<SecurityUnavailableException>(() =>
            handler.Handle(new ResendInvitationCommand(user.Id), CancellationToken.None));

        user.AuthorizationVersion.Should().Be(1);
        context.AuditLogs.Should().BeEmpty();
        _invitationIssuerMock.Verify(x => x.IssueAsync(It.IsAny<User>(), It.IsAny<string>(),
            It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()), Times.Never);
        _emailServiceMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ResendInvitation_FailedCommit_DoesNotIndependentlySaveOrSend()
    {
        using var context = TestDbContextFactory.Create();
        var user = await SeedResendUserAsync(context, Guid.NewGuid());
        SetSystemAdminCaller();
        var coordinator = new Mock<IAuthorizationMutationCoordinator>();
        coordinator.Setup(x => x.ExecuteAsync(It.IsAny<MutationRequest>(), It.IsAny<Guid>(),
                It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .Returns(async (MutationRequest _, Guid _, Func<CancellationToken, Task> persist, CancellationToken ct) =>
            {
                await persist(ct);
                throw new SecurityUnavailableException();
            });
        var issuer = new InvitationIssuer(new IdentitySync(context, new Mock<IAuthIdentityClient>().Object));
        var handler = new ResendInvitationCommandHandler(context, _currentUserMock.Object,
            _emailServiceMock.Object, NullLogger<ResendInvitationCommandHandler>.Instance,
            issuer, coordinator.Object);

        await Assert.ThrowsAsync<SecurityUnavailableException>(() =>
            handler.Handle(new ResendInvitationCommand(user.Id), CancellationToken.None));

        (await context.Users.AsNoTracking().SingleAsync(x => x.Id == user.Id)).AuthorizationVersion.Should().Be(1);
        context.AuditLogs.AsNoTracking().Should().BeEmpty();
        context.OutboxMessages.AsNoTracking().Should().BeEmpty();
        _emailServiceMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ResendInvitation_ExistingReceiptWithoutCallback_DoesNotSendOrClaimSuccess()
    {
        using var context = TestDbContextFactory.Create();
        var user = await SeedResendUserAsync(context, Guid.NewGuid());
        SetSystemAdminCaller();
        var coordinator = new Mock<IAuthorizationMutationCoordinator>();
        coordinator.Setup(x => x.ExecuteAsync(It.IsAny<MutationRequest>(), It.IsAny<Guid>(),
                It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MutationReceipt(Guid.NewGuid(), 1, AuthorizationOperationStatus.Pending));
        var handler = new ResendInvitationCommandHandler(context, _currentUserMock.Object,
            _emailServiceMock.Object, NullLogger<ResendInvitationCommandHandler>.Instance,
            _invitationIssuerMock.Object, coordinator.Object);

        await Assert.ThrowsAsync<AuthorizationMutationPendingException>(() =>
            handler.Handle(new ResendInvitationCommand(user.Id), CancellationToken.None));

        user.AuthorizationVersion.Should().Be(1);
        _invitationIssuerMock.Verify(x => x.IssueAsync(It.IsAny<User>(), It.IsAny<string>(),
            It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()), Times.Never);
        _emailServiceMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ResendInvitation_MissingCoordinator_FailsClosed()
    {
        using var context = TestDbContextFactory.Create();
        var user = await SeedResendUserAsync(context, Guid.NewGuid());
        SetSystemAdminCaller();
        var handler = new ResendInvitationCommandHandler(context, _currentUserMock.Object,
            _emailServiceMock.Object, NullLogger<ResendInvitationCommandHandler>.Instance,
            _invitationIssuerMock.Object);

        await Assert.ThrowsAsync<SecurityUnavailableException>(() =>
            handler.Handle(new ResendInvitationCommand(user.Id), CancellationToken.None));

        user.AuthorizationVersion.Should().Be(1);
        _emailServiceMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ResendInvitation_EmailFailure_PreservesCommittedMutation()
    {
        using var context = TestDbContextFactory.Create();
        var user = await SeedResendUserAsync(context, Guid.NewGuid());
        SetSystemAdminCaller();
        _emailServiceMock.Setup(x => x.SendUserActivationEmailAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Synthetic delivery failure"));
        var issuer = new InvitationIssuer(new IdentitySync(context, new Mock<IAuthIdentityClient>().Object));
        var handler = new ResendInvitationCommandHandler(context, _currentUserMock.Object,
            _emailServiceMock.Object, NullLogger<ResendInvitationCommandHandler>.Instance,
            issuer, CreateCommittingCoordinator(context).Object);

        var result = await handler.Handle(new ResendInvitationCommand(user.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        (await context.Users.AsNoTracking().SingleAsync(x => x.Id == user.Id)).AuthorizationVersion.Should().Be(2);
        context.OutboxMessages.AsNoTracking().Should().ContainSingle();
        context.AuditLogs.AsNoTracking().Should().ContainSingle(a => a.EntityId == user.Id);
    }

    private Guid SetSystemAdminCaller()
    {
        var caller = Guid.NewGuid();
        _currentUserMock.Setup(x => x.IsAuthenticated).Returns(true);
        _currentUserMock.Setup(x => x.UserId).Returns(caller);
        _currentUserMock.Setup(x => x.Role).Returns("SystemAdmin");
        return caller;
    }

    private static async Task<User> SeedResendUserAsync(AppDbContext context, Guid? tenantId)
    {
        var user = new User(tenantId, null, "invitee@example.test", "Test", "Invitee", null);
        context.Users.Add(user);
        await context.SaveChangesAsync();
        user.CreatedAt = DateTime.UtcNow.AddMinutes(-5);
        await context.SaveChangesAsync();
        return user;
    }

    private static Mock<IAuthorizationMutationCoordinator> CreateCommittingCoordinator(
        AppDbContext context, Action<MutationRequest, Guid>? committed = null)
    {
        var coordinator = new Mock<IAuthorizationMutationCoordinator>();
        coordinator.Setup(x => x.ExecuteAsync(It.IsAny<MutationRequest>(), It.IsAny<Guid>(),
                It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .Returns(async (MutationRequest request, Guid caller, Func<CancellationToken, Task> persist, CancellationToken ct) =>
            {
                await persist(ct);
                await context.SaveChangesAsync(ct);
                committed?.Invoke(request, caller);
                return new MutationReceipt(Guid.NewGuid(), 1, AuthorizationOperationStatus.Pending);
            });
        return coordinator;
    }

    [Fact]
    public async Task CancelInvitation_AccidentalExternalUser_PerformsHardDelete()
    {
        using var context = TestDbContextFactory.Create();
        var role = new Role(Guid.NewGuid(), "Employee", "Nhân viên");
        context.Roles.Add(role);

        var user = new User(Guid.NewGuid(), null, "wrong@example.com", "Wrong", "Email", null)
        {
            EmailConfirmed = false,
            IsActive = false,
            LastLoginAt = null // Never logged in
        };
        context.Users.Add(user);
        context.UserRoles.Add(new UserRole(Guid.NewGuid(), user.Id, role.Id));
        context.UserStorageQuotas.Add(new UserStorageQuota
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            QuotaBytes = 5L * 1024 * 1024 * 1024,
            UsedBytes = 0
        });
        await context.SaveChangesAsync();

        _currentUserMock.Setup(u => u.IsAuthenticated).Returns(true);
        _currentUserMock.Setup(u => u.UserId).Returns(Guid.NewGuid());
        _currentUserMock.Setup(u => u.Role).Returns("SystemAdmin");

        var handler = new CancelInvitationCommandHandler(
            context,
            _currentUserMock.Object,
            NullLogger<CancelInvitationCommandHandler>.Instance);

        var result = await handler.Handle(new CancelInvitationCommand(user.Id), CancellationToken.None);
        result.IsSuccess.Should().BeTrue();
        result.Value!.CleanupAction.Should().Be("HARD_DELETED");

        // Verify user and quota hard-deleted
        context.Users.Any(u => u.Id == user.Id).Should().BeFalse();
        context.UserRoles.Any(ur => ur.UserId == user.Id).Should().BeFalse();
        context.UserStorageQuotas.Any(q => q.UserId == user.Id).Should().BeFalse();
    }

    // ExternalFolders.NodeId là khóa đa hình, không có FK, nên CSDL không chặn việc xóa User còn
    // bản ghi này. Hard delete bỏ sót nó sẽ để lại hàng mồ côi trỏ tới một thư mục Drive của người
    // dùng không còn tồn tại — trái với chính thông báo "đã xóa sạch tài khoản khỏi hệ thống".
    [Fact]
    public async Task CancelInvitation_HardDelete_AlsoRemovesExternalFolderMappings()
    {
        using var context = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();

        var user = new User(tenantId, Guid.NewGuid(), "stranger@example.com", "Stranger", "Person", null)
        {
            EmailConfirmed = false,
            IsActive = true,
            LastLoginAt = null
        };
        context.Users.Add(user);
        context.ExternalFolders.Add(new ExternalFolder
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            StorageProviderId = Guid.NewGuid(),
            NodeKind = Domain.Enums.ExternalFolderNodeKind.UserRoot,
            NodeId = user.Id,
            ExternalFolderId = "drive-folder-id"
        });
        await context.SaveChangesAsync();

        _currentUserMock.Setup(u => u.IsAuthenticated).Returns(true);
        _currentUserMock.Setup(u => u.UserId).Returns(Guid.NewGuid());
        _currentUserMock.Setup(u => u.Role).Returns("SystemAdmin");

        var handler = new CancelInvitationCommandHandler(
            context,
            _currentUserMock.Object,
            NullLogger<CancelInvitationCommandHandler>.Instance);

        var result = await handler.Handle(new CancelInvitationCommand(user.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.CleanupAction.Should().Be("HARD_DELETED");
        context.Users.Any(u => u.Id == user.Id).Should().BeFalse();
        context.ExternalFolders.Any(f => f.NodeId == user.Id).Should()
            .BeFalse("ánh xạ thư mục ngoài phải bị dọn cùng tài khoản, nếu không sẽ thành hàng mồ côi");
    }

    // DMS không bao giờ ghi EmailConfirmed/LastLoginAt (Auth giữ trạng thái đăng nhập), nên tiêu chí
    // "chưa kích hoạt" tính theo dữ liệu DMS đúng với MỌI tài khoản thật — kể cả admin đang làm việc.
    // Phải hỏi Auth, và tài khoản đã kích hoạt thì không được hủy lời mời (phải dùng Offboard).
    [Fact]
    public async Task CancelInvitation_AuthSaysActivated_RefusesInsteadOfDeleting()
    {
        using var context = TestDbContextFactory.Create();
        var user = new User(Guid.NewGuid(), Guid.NewGuid(), "active.admin@example.com", "Active", "Admin", null)
        {
            EmailConfirmed = false,
            IsActive = true,
            LastLoginAt = null
        };
        context.Users.Add(user);
        await context.SaveChangesAsync();

        _currentUserMock.Setup(u => u.IsAuthenticated).Returns(true);
        _currentUserMock.Setup(u => u.UserId).Returns(Guid.NewGuid());
        _currentUserMock.Setup(u => u.Role).Returns("SystemAdmin");

        var activation = new Mock<IAuthIdentityClient>();
        activation.Setup(x => x.IsActivatedAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var handler = new CancelInvitationCommandHandler(
            context,
            _currentUserMock.Object,
            NullLogger<CancelInvitationCommandHandler>.Instance,
            authIdentityClient: activation.Object);

        var result = await handler.Handle(new CancelInvitationCommand(user.Id), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Contain("đã kích hoạt");
        context.Users.Any(u => u.Id == user.Id).Should().BeTrue("tài khoản đang dùng thật không được xóa");
    }

    // Không hỏi được Auth thì không được suy ra "chưa kích hoạt" — hậu quả là xóa vĩnh viễn.
    [Fact]
    public async Task CancelInvitation_AuthUnreachable_FallsBackToUnlinkNotDelete()
    {
        using var context = TestDbContextFactory.Create();
        var user = new User(Guid.NewGuid(), Guid.NewGuid(), "unknown.state@example.com", "Unknown", "State", null)
        {
            EmailConfirmed = false,
            IsActive = true,
            LastLoginAt = null
        };
        context.Users.Add(user);
        await context.SaveChangesAsync();

        _currentUserMock.Setup(u => u.IsAuthenticated).Returns(true);
        _currentUserMock.Setup(u => u.UserId).Returns(Guid.NewGuid());
        _currentUserMock.Setup(u => u.Role).Returns("SystemAdmin");

        var activation = new Mock<IAuthIdentityClient>();
        activation.Setup(x => x.IsActivatedAsync(user.Id, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new CleanArchCqrs.Application.Common.Exceptions.SecurityUnavailableException());

        var handler = new CancelInvitationCommandHandler(
            context,
            _currentUserMock.Object,
            NullLogger<CancelInvitationCommandHandler>.Instance,
            authIdentityClient: activation.Object);

        var result = await handler.Handle(new CancelInvitationCommand(user.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.CleanupAction.Should().Be("UNLINKED_FORMER_EMPLOYEE");
        context.Users.Any(u => u.Id == user.Id).Should().BeTrue();
    }

    // Hard delete chỉ dành cho tài khoản "mới toanh gửi nhầm". Khi tài khoản đã có bản ghi mà CSDL
    // bảo vệ bằng RESTRICT (Folders.OwnerId, QuotaHistories.AccountId...), xóa cứng bị DB từ chối
    // (lỗi 1451) và handler không bắt exception → HTTP 500. Những tài khoản đó phải đi nhánh gỡ liên kết.
    [Fact]
    public async Task CancelInvitation_NeverLoggedInButOwnsFolder_UnlinksInsteadOfHardDelete()
    {
        using var context = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var deptId = Guid.NewGuid();

        var user = new User(tenantId, deptId, "owns.folder@example.com", "Owns", "Folder", null)
        {
            EmailConfirmed = false,
            IsActive = true,
            LastLoginAt = null
        };
        context.Users.Add(user);
        context.Folders.Add(new Folder
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Name = "[Bàn giao] Owns Folder",
            OwnerId = user.Id,
            DriveOwnerId = user.Id
        });
        await context.SaveChangesAsync();

        _currentUserMock.Setup(u => u.IsAuthenticated).Returns(true);
        _currentUserMock.Setup(u => u.UserId).Returns(Guid.NewGuid());
        _currentUserMock.Setup(u => u.Role).Returns("SystemAdmin");

        var handler = new CancelInvitationCommandHandler(
            context,
            _currentUserMock.Object,
            NullLogger<CancelInvitationCommandHandler>.Instance);

        var result = await handler.Handle(new CancelInvitationCommand(user.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.CleanupAction.Should().Be("UNLINKED_FORMER_EMPLOYEE");
        context.Users.Any(u => u.Id == user.Id).Should().BeTrue("không được xóa tài khoản còn bản ghi tham chiếu");
    }

    [Fact]
    public async Task CancelInvitation_NeverLoggedInButHasQuotaHistory_UnlinksInsteadOfHardDelete()
    {
        using var context = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();

        var user = new User(tenantId, Guid.NewGuid(), "has.history@example.com", "Has", "History", null)
        {
            EmailConfirmed = false,
            IsActive = true,
            LastLoginAt = null
        };
        context.Users.Add(user);
        context.QuotaHistories.Add(new QuotaHistory
        {
            Id = Guid.NewGuid(),
            AccountId = user.Id,
            EventType = Domain.Enums.QuotaHistoryEventType.InitialGrant,
            OldQuotaBytes = 0,
            NewQuotaBytes = 1024,
            OccurredAt = DateTime.UtcNow
        });
        await context.SaveChangesAsync();

        _currentUserMock.Setup(u => u.IsAuthenticated).Returns(true);
        _currentUserMock.Setup(u => u.UserId).Returns(Guid.NewGuid());
        _currentUserMock.Setup(u => u.Role).Returns("SystemAdmin");

        var handler = new CancelInvitationCommandHandler(
            context,
            _currentUserMock.Object,
            NullLogger<CancelInvitationCommandHandler>.Instance);

        var result = await handler.Handle(new CancelInvitationCommand(user.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.CleanupAction.Should().Be("UNLINKED_FORMER_EMPLOYEE");
        context.Users.Any(u => u.Id == user.Id).Should().BeTrue("không được xóa tài khoản còn lịch sử quota");
    }

    [Fact]
    public async Task CancelInvitation_FormerEmployee_PerformsUnlinkAndDeactivate()
    {
        using var context = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var deptId = Guid.NewGuid();

        var user = new User(tenantId, deptId, "former@example.com", "Former", "Employee", null)
        {
            EmailConfirmed = false,
            IsActive = false,
            LastLoginAt = DateTime.UtcNow.AddMonths(-2) // Had logged in before
        };
        context.Users.Add(user);
        await context.SaveChangesAsync();

        _currentUserMock.Setup(u => u.IsAuthenticated).Returns(true);
        _currentUserMock.Setup(u => u.UserId).Returns(Guid.NewGuid());
        _currentUserMock.Setup(u => u.Role).Returns("SystemAdmin");

        var handler = new CancelInvitationCommandHandler(
            context,
            _currentUserMock.Object,
            NullLogger<CancelInvitationCommandHandler>.Instance);

        var result = await handler.Handle(new CancelInvitationCommand(user.Id), CancellationToken.None);
        result.IsSuccess.Should().BeTrue();
        result.Value!.CleanupAction.Should().Be("UNLINKED_FORMER_EMPLOYEE");

        // Verify user preserved but unlinked
        var preservedUser = context.Users.First(u => u.Id == user.Id);
        preservedUser.TenantId.Should().BeNull();
        preservedUser.DepartmentId.Should().BeNull();
        preservedUser.IsActive.Should().BeFalse();
    }

    [Fact]
    public async Task GetPendingInvitations_ScopedByTenantAdmin_OnlyReturnsOwnTenant()
    {
        using var context = TestDbContextFactory.Create();
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();

        var userA = new User(tenantA, null, "userA@a.com", "User", "A", null) { EmailConfirmed = false };
        var userB = new User(tenantB, null, "userB@b.com", "User", "B", null) { EmailConfirmed = false };
        context.Users.AddRange(userA, userB);
        await context.SaveChangesAsync();

        _currentUserMock.Setup(u => u.IsAuthenticated).Returns(true);
        _currentUserMock.Setup(u => u.UserId).Returns(Guid.NewGuid());
        _currentUserMock.Setup(u => u.Role).Returns("TenantAdmin");
        _currentUserMock.Setup(u => u.TenantId).Returns(tenantA);

        // Auth la nguon su that cho trang thai kich hoat; chua kich hoat thi loi moi con pending.
        var activation = new Mock<IAuthIdentityClient>();
        activation.Setup(x => x.IsActivatedAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var handler = new GetPendingInvitationsQueryHandler(context, _currentUserMock.Object, activation.Object);
        var result = await handler.Handle(new GetPendingInvitationsQuery(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Items.Should().ContainSingle(i => i.UserId == userA.Id);
        result.Value.Items.Any(i => i.UserId == userB.Id).Should().BeFalse();
    }

    [Fact]
    public async Task GetPendingInvitations_ScopedBySystemAdmin_OnlyReturnsTenantAdminInvitations()
    {
        using var context = TestDbContextFactory.Create();
        var tenant = Guid.NewGuid();

        var tenantAdminRole = new Role(Guid.NewGuid(), "TenantAdmin", "Tenant Administrator");
        var employeeRole = new Role(Guid.NewGuid(), "Employee", "Regular Employee");
        context.Roles.AddRange(tenantAdminRole, employeeRole);

        var tenantAdminUser = new User(tenant, null, "admin@tenant.com", "Admin", "Tenant", null) { EmailConfirmed = false };
        tenantAdminUser.UserRoles.Add(new UserRole { RoleId = tenantAdminRole.Id, Role = tenantAdminRole, UserId = tenantAdminUser.Id });

        var employeeUser = new User(tenant, Guid.NewGuid(), "employee@tenant.com", "Emp", "One", null) { EmailConfirmed = false };
        employeeUser.UserRoles.Add(new UserRole { RoleId = employeeRole.Id, Role = employeeRole, UserId = employeeUser.Id });

        context.Users.AddRange(tenantAdminUser, employeeUser);
        await context.SaveChangesAsync();

        _currentUserMock.Setup(u => u.IsAuthenticated).Returns(true);
        _currentUserMock.Setup(u => u.UserId).Returns(Guid.NewGuid());
        _currentUserMock.Setup(u => u.Role).Returns("SystemAdmin");

        var activation = new Mock<IAuthIdentityClient>();
        activation.Setup(x => x.IsActivatedAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var handler = new GetPendingInvitationsQueryHandler(context, _currentUserMock.Object, activation.Object);
        var result = await handler.Handle(new GetPendingInvitationsQuery(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Items.Should().ContainSingle(i => i.UserId == tenantAdminUser.Id);
        result.Value.Items.Any(i => i.UserId == employeeUser.Id).Should().BeFalse();
    }
}
